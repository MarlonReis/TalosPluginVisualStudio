using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TalosStep.Ide.Engine.Features;
using TalosStep.Ide.Engine.Matching;
using TalosStep.Ide.Engine.Projects;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Workspace;

/// <summary>
/// Answers the questions of the client. A change is only noted when it arrives. The next request of a project applies all of them at
/// once and always reads the newest text, so an old analysis cannot replace a newer one.
/// </summary>
public sealed class AnalysisWorkspace(
    IProjectLoader loader,
    IFeatureAnalyzer analyzer,
    IStepMatcher matcher,
    ICaseCatalog catalog,
    WorkspaceLimits limits)
{
    private readonly Lock gate = new();
    private readonly DocumentStore store = new(limits.FileSize);

    /// <summary>The project that was used last is at the end.</summary>
    private readonly List<Entry> entries = [];

    private string trust = string.Empty;
    private ImmutableArray<string> trusted = [];

    /// <summary>Creates a workspace with the default parts.</summary>
    public static AnalysisWorkspace CreateDefault() =>
        new(new ProjectLoader(), new FeatureAnalyzer(), new StepMatcher(), new CaseCatalog(), new WorkspaceLimits());

    /// <summary>Sets the folders whose projects MSBuild may evaluate. A different value forgets every project.</summary>
    /// <param name="folders">Absolute paths with <see cref="TrustedFolders.Separator"/> between them, or empty for none.</param>
    public void SetTrust(string folders)
    {
        lock (gate)
        {
            if (trust != folders)
            {
                (trust, trusted) = (folders, TrustedFolders.Parse(folders));
                entries.Clear();
            }
        }
    }

    public void Change(IEnumerable<DocumentChange> changes)
    {
        foreach (DocumentChange change in changes)
        {
            string path = RequirePath(change.Path, ProtocolErrorCodes.InvalidDocument, "The document");
            if (store.TryApply(new DocumentChange { Path = path, Version = change.Version, Text = change.Text }))
            {
                lock (gate)
                {
                    entries.ForEach(entry => entry.Note(path));
                }
            }
        }
    }

    /// <summary>Reads a file again in the next request, because it may have changed on disk. The text of an editor still wins.</summary>
    public void Refresh(string path)
    {
        lock (gate)
        {
            entries.ForEach(entry => entry.Note(path));
        }
    }

    public void Close(string projectFile)
    {
        string path = RequirePath(projectFile, ProtocolErrorCodes.InvalidProject, "The project");
        lock (gate)
        {
            entries.RemoveAll(entry => ProjectPaths.Comparer.Equals(entry.ProjectFile, path));
        }
    }

    public Task<FeatureListResult> ListFeaturesAsync(string projectFile, CancellationToken cancellationToken) =>
        UseAsync(projectFile, project => new FeatureListResult
        {
            IsPartial = project.IsPartial,
            Features = [.. project.Documents.OrderBy(document => document.Path, StringComparer.Ordinal).Select(Describe)],
            Diagnostics = catalog.FindDuplicates(project.Documents),
        }, cancellationToken);

    public Task<BindingListResult> ListBindingsAsync(string projectFile, CancellationToken cancellationToken) =>
        UseAsync(projectFile, project => new BindingListResult
        {
            IsPartial = project.IsPartial,
            Targets =
            [
                .. project.Bindings.Targets.Select(target => new TargetBindingsInfo
                {
                    TargetFramework = target.Framework,
                    Registries = [.. target.Registries.Select(registry => registry.Info)],
                }),
            ],
        }, cancellationToken);

    public Task<FeatureResult> AnalyzeAsync(FeatureRequest request, CancellationToken cancellationToken) =>
        UseFeatureAsync(request, (_, document) => Describe(document), cancellationToken);

    public Task<StepMatchResult> MatchAsync(FeatureRequest request, CancellationToken cancellationToken) =>
        UseFeatureAsync(
            request,
            (project, document) => matcher.Match(document, project.Bindings, project.IsPartial, cancellationToken),
            cancellationToken);

    /// <summary>Returns the newest state of a project. It never changes, so it can be used after another change arrives.</summary>
    public Task<ProjectSnapshot> ReadAsync(string projectFile, CancellationToken cancellationToken) =>
        UseAsync(projectFile, project => new ProjectSnapshot(
            Path.GetFullPath(projectFile),
            project.IsPartial,
            [.. project.Documents.OrderBy(document => document.Path, StringComparer.Ordinal)],
            project.Bindings,
            project.Sources), cancellationToken);

    private static string RequirePath(string path, int errorCode, string subject) => Path.IsPathFullyQualified(path)
        ? Path.GetFullPath(path)
        : throw new EngineException(errorCode, subject + " must be an absolute path.");

    private FeatureResult Describe(FeatureDocument document) => new()
    {
        Path = document.Path,
        Version = document.Version,
        Name = document.Tree?.Name,
        IsValid = document.IsValid,
        Cases = catalog.List(document),
        Diagnostics = document.Diagnostics,
    };

    private Task<T> UseFeatureAsync<T>(
        FeatureRequest request, Func<ProjectAnalysis, FeatureDocument, T> answer, CancellationToken cancellationToken)
    {
        string path = RequirePath(request.Path, ProtocolErrorCodes.InvalidDocument, "The feature file");
        if (!ProjectPaths.HasExtension(path, ".feature"))
        {
            throw new EngineException(ProtocolErrorCodes.InvalidDocument, "The document must be a .feature file.");
        }

        if (request.Text is not null)
        {
            Change([new DocumentChange { Path = path, Version = request.Version, Text = request.Text }]);
        }

        return UseAsync(request.ProjectFile, project => project.Find(path, cancellationToken) is { } document
            ? answer(project, document)
            : throw new EngineException(ProtocolErrorCodes.InvalidDocument, "The feature file does not exist."), cancellationToken);
    }

    private async Task<T> UseAsync<T>(string projectFile, Func<ProjectAnalysis, T> answer, CancellationToken cancellationToken)
    {
        string path = RequirePath(projectFile, ProtocolErrorCodes.InvalidProject, "The project");
        if (!ProjectPaths.HasExtension(path, ".csproj") || !File.Exists(path))
        {
            throw new EngineException(ProtocolErrorCodes.InvalidProject, "The project must be an existing .csproj file.");
        }

        (Entry entry, bool isTrusted) = Enter(path);
        await entry.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ImmutableArray<string> changed = entry.TakeChanges();
            try
            {
                if (entry.Project is null || changed.Any(ProjectAnalysis.NeedsReload))
                {
                    ProjectSources sources = await loader.LoadAsync(path, isTrusted, cancellationToken).ConfigureAwait(false);
                    entry.Project = ProjectAnalysis.Create(sources, store, analyzer, limits, cancellationToken);
                }
                else
                {
                    entry.Project.Apply(changed, cancellationToken);
                }
            }
            catch
            {
                // The next request must see the same changes.
                foreach (string item in changed)
                {
                    entry.Note(item);
                }

                throw;
            }

            return answer(entry.Project);
        }
        finally
        {
            entry.Gate.Release();
        }
    }

    private (Entry Entry, bool IsTrusted) Enter(string projectFile)
    {
        lock (gate)
        {
            Entry entry = entries.Find(item => ProjectPaths.Comparer.Equals(item.ProjectFile, projectFile)) ?? new Entry(projectFile);
            entries.Remove(entry);
            entries.Add(entry);
            if (entries.Count > limits.Projects)
            {
                entries.RemoveAt(0);
            }

            return (entry, TrustedFolders.Cover(trusted, projectFile));
        }
    }

    private sealed class Entry(string projectFile)
    {
        private readonly Lock changesGate = new();
        private readonly HashSet<string> changes = new(ProjectPaths.Comparer);

        public string ProjectFile { get; } = projectFile;

        /// <summary>It never creates a wait handle, so it needs no disposal.</summary>
        public SemaphoreSlim Gate { get; } = new(1, 1);

        public ProjectAnalysis? Project { get; set; }

        public void Note(string path)
        {
            lock (changesGate)
            {
                changes.Add(path);
            }
        }

        public ImmutableArray<string> TakeChanges()
        {
            lock (changesGate)
            {
                ImmutableArray<string> result = [.. changes];
                changes.Clear();
                return result;
            }
        }
    }
}
