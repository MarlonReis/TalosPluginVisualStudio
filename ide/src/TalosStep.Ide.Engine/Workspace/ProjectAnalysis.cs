using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using TalosStep.Ide.Engine.Definitions;
using TalosStep.Ide.Engine.Features;
using TalosStep.Ide.Engine.Projects;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Workspace;

/// <summary>The analyzed state of one project. Only one request at a time uses it.</summary>
internal sealed class ProjectAnalysis
{
    private readonly ProjectSources sources;
    private readonly DocumentStore store;
    private readonly IFeatureAnalyzer analyzer;
    private readonly ConcurrentDictionary<string, FeatureDocument> documents = new(ProjectPaths.Comparer);
    private readonly ConcurrentDictionary<string, DiagnosticCode> unreadable = new(ProjectPaths.Comparer);
    private readonly BindingIndex index;

    private ProjectAnalysis(ProjectSources sources, DocumentStore store, IFeatureAnalyzer analyzer, CancellationToken cancellationToken)
    {
        this.sources = sources;
        this.store = store;
        this.analyzer = analyzer;
        index = BindingIndex.Create(sources, ReadSource, cancellationToken);
        sources.FeatureFiles.AsParallel().WithCancellation(cancellationToken).ForAll(path => Refresh(path, cancellationToken));
    }

    /// <summary>A C# file that cannot be read can hide definitions.</summary>
    public bool IsPartial => sources.IsPartial || !unreadable.IsEmpty;

    public IEnumerable<FeatureDocument> Documents => documents.Values;

    public BindingSnapshot Bindings => index.Current;

    public SourceCode Sources => index.Sources;

    public static ProjectAnalysis Create(
        ProjectSources sources,
        DocumentStore store,
        IFeatureAnalyzer analyzer,
        WorkspaceLimits limits,
        CancellationToken cancellationToken)
    {
        bool isOverLimit = sources.Targets.Any(target => target.SourceFiles.Length > limits.SourceFiles);
        ProjectSources used = !isOverLimit ? sources : sources with
        {
            IsPartial = true,
            Targets = [.. sources.Targets.Select(target => target with { SourceFiles = [.. target.SourceFiles.Take(limits.SourceFiles)] })],
        };
        return new ProjectAnalysis(used, store, analyzer, cancellationToken);
    }

    /// <summary>Returns the document, or null when the file does not exist.</summary>
    public FeatureDocument? Find(string path, CancellationToken cancellationToken)
    {
        if (!documents.ContainsKey(path))
        {
            Refresh(path, cancellationToken);
        }

        return documents.GetValueOrDefault(path);
    }

    /// <summary>True when the list of files or the options of the compiler can be different now.</summary>
    public static bool NeedsReload(string path) =>
        ProjectPaths.HasExtension(path, ".csproj") || ProjectPaths.HasExtension(path, ".props") || ProjectPaths.HasExtension(path, ".targets");

    /// <summary>Reads only the changed files.</summary>
    public void Apply(IReadOnlyCollection<string> paths, CancellationToken cancellationToken)
    {
        foreach (string path in paths.Where(path => ProjectPaths.HasExtension(path, ".feature") && IsMember(path, documents.ContainsKey(path))))
        {
            Refresh(path, cancellationToken);
        }

        SourceChange[] changes =
        [
            .. paths.Where(path => ProjectPaths.HasExtension(path, ".cs") && IsMember(path, index.Contains(path)))
                .Select(path => new SourceChange(path, ReadSource(path))),
        ];
        if (changes.Length > 0)
        {
            index.Update(changes, cancellationToken);
        }
    }

    private bool IsMember(string path, bool isKnown) => isKnown || ProjectPaths.IsInsideProject(sources.ProjectFile, path);

    private string? ReadSource(string path)
    {
        DocumentText current = store.Read(path);
        if (current.Problem is { } problem)
        {
            unreadable[path] = problem;
        }
        else
        {
            unreadable.TryRemove(path, out _);
        }

        return current.Text;
    }

    private void Refresh(string path, CancellationToken cancellationToken)
    {
        FeatureDocument? previous = documents.GetValueOrDefault(path);
        DocumentText current = store.Read(path);
        if (current.Text is { } text)
        {
            documents[path] = analyzer.Analyze(path, text, current.Version, previous, cancellationToken);
        }
        else if (current.Problem is { } problem)
        {
            string message = problem == DiagnosticCode.TooLarge
                ? "The file is too large to analyze."
                : "The file cannot be opened or is not valid UTF-8.";
            DiagnosticInfo diagnostic = new(new SourcePosition(path, 1, 1), 1, problem, DiagnosticSeverity.Error, message);
            documents[path] = new FeatureDocument(
                path, string.Empty, current.Version, null, previous?.LastValidTree, [], [diagnostic]);
        }
        else
        {
            documents.TryRemove(path, out _);
        }
    }
}
