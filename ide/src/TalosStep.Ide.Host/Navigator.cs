using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TalosStep.Ide.Engine;
using TalosStep.Ide.Engine.Editing;
using TalosStep.Ide.Engine.Editor;
using TalosStep.Ide.Engine.Features;
using TalosStep.Ide.Engine.Matching;
using TalosStep.Ide.Engine.Navigation;
using TalosStep.Ide.Engine.Projects;
using TalosStep.Ide.Engine.Results;
using TalosStep.Ide.Engine.Settings;
using TalosStep.Ide.Engine.Workspace;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Host;

/// <summary>
/// Answers questions about one file. It finds the project by itself and watches its folder, because the client only tells about the files
/// that are open.
/// </summary>
internal sealed class Navigator(
    AnalysisWorkspace workspace, IStepMatcher matcher, ICaseResults results, Func<string, Action<string, bool>, Action, IDisposable> watch)
    : IDisposable
{
    private readonly UsageFinder usages = new(matcher, results);
    private readonly SentenceRenamer renamer = new(matcher);
    private readonly CaseCatalog catalog = new();
    private readonly Lock gate = new();
    private readonly Dictionary<string, IDisposable> watchers = new(StringComparer.OrdinalIgnoreCase);

    public async Task<UsageListResult> ListUsagesAsync(string path, CancellationToken cancellationToken) =>
        await ReadAsync(path, cancellationToken).ConfigureAwait(false) is { } project
            ? usages.List(project, path, cancellationToken)
            : new UsageListResult { IsPartial = false, Definitions = [] };

    public async Task<ResultListResult> ListResultsAsync(string path, CancellationToken cancellationToken) =>
        (await ReadAsync(path, cancellationToken).ConfigureAwait(false)) is { } project && project.Find(path) is { } document
            ? usages.ListResults(project, document)
            : new ResultListResult { Cases = [] };

    /// <summary>Every case of a project, also of one that this process did not read yet.</summary>
    public async Task<CaseListResult> ListCasesAsync(string projectFile, CancellationToken cancellationToken) =>
        usages.ListCases(await ReadProjectAsync(projectFile, cancellationToken).ConfigureAwait(false), catalog);

    public async Task<RenameSentenceResult> RenameAsync(RenameSentenceRequest request, CancellationToken cancellationToken)
    {
        ProjectSnapshot? project = await ReadAsync(request.Definition.Path, cancellationToken).ConfigureAwait(false);
        if (project is null || DefinitionDetails.Find(project.Bindings, request.Definition)?.Info.Text != request.OldText)
        {
            return new RenameSentenceResult { Refusal = RenameRefusal.NotFound, Files = [] };
        }

        SentenceRename rename = renamer.Rename(project, request.Definition, request.NewText, cancellationToken);
        return new RenameSentenceResult
        {
            Refusal = rename.Refusal,
            Files =
            [
                .. rename.Files.Select(file => EditsOf(file)),
            ],
        };
    }

    /// <summary>The masks of the project of a file. Without a project, nothing is known.</summary>
    public async Task<MaskList> ListMasksAsync(string path, CancellationToken cancellationToken) =>
        await ReadAsync(path, cancellationToken).ConfigureAwait(false) is { } project
            ? MaskReader.Read(project, cancellationToken)
            : new MaskList([], IsCertain: false);

    /// <summary>Writes the positions as an editor counts them, from 1.</summary>
    public static FileEditInfo EditsOf(FileChange file) => new()
    {
        Path = file.Path,
        OriginalText = file.Original!,
        Edits =
        [
            .. file.Changes.Select(change => new TextEditInfo(
                change.Range.Start.Line + 1,
                change.Range.Start.Character + 1,
                change.Range.End.Line + 1,
                change.Range.End.Character + 1,
                change.NewText)),
        ],
    };

    public void Dispose()
    {
        lock (gate)
        {
            foreach (IDisposable watcher in watchers.Values)
            {
                watcher.Dispose();
            }

            watchers.Clear();
        }
    }

    /// <summary>Returns the project of a file, or null when it has none that uses TalosStep.</summary>
    public async Task<ProjectSnapshot?> ReadAsync(string path, CancellationToken cancellationToken)
    {
        if (!Path.IsPathFullyQualified(path))
        {
            throw new EngineException(ProtocolErrorCodes.InvalidDocument, "The document must be an absolute path.");
        }

        if (ProjectLocator.Find(path) is not { } project)
        {
            return null;
        }

        return await ReadProjectAsync(project, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Returns the current state of a project.</summary>
    public async Task<ProjectSnapshot> ReadProjectAsync(string projectFile, CancellationToken cancellationToken)
    {
        if (File.Exists(projectFile) && !IsWatched(projectFile))
        {
            // Without a watcher, only a new analysis is certain to be current.
            workspace.Close(projectFile);
        }

        return await workspace.ReadAsync(projectFile, cancellationToken).ConfigureAwait(false);
    }

    private bool IsWatched(string project)
    {
        lock (gate)
        {
            if (watchers.ContainsKey(project))
            {
                return true;
            }

            try
            {
                watchers.Add(project, watch(
                    Path.GetDirectoryName(project)!, (path, isListChange) => OnChange(project, path, isListChange), () => workspace.Close(project)));
            }
            catch (IOException)
            {
                // The system limits the number of watched folders.
            }

            // What changed before the watcher started is unknown.
            return false;
        }
    }

    private void OnChange(string project, string path, bool isListChange)
    {
        switch (ProjectLocator.Classify(project, path, isListChange))
        {
            case DiskChange.File:
                workspace.Refresh(path);
                break;
            case DiskChange.Folder:
                workspace.Close(project);
                break;
        }
    }
}
