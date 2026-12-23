using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using TalosStep.Ide.Engine;
using TalosStep.Ide.Engine.Editor;
using TalosStep.Ide.Engine.Features;
using TalosStep.Ide.Engine.Matching;
using TalosStep.Ide.Engine.Projects;
using TalosStep.Ide.Engine.Workspace;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Host.Lsp;

/// <summary>
/// The open features and what the client was told about them. A feature of a project without TalosStep gets no answer, so another
/// extension can take care of it.
/// </summary>
internal sealed class EditorSession : IDisposable
{
    private readonly AnalysisWorkspace workspace;
    private readonly ProblemFinder problems;
    private readonly Func<string, Action<string, bool>, Action, IDisposable> watch;
    private readonly TimeSpan pause;
    private readonly TextWriter log;
    private readonly CancellationTokenSource lifetime = new();

    /// <summary>One queue keeps the messages in the order in which they were decided.</summary>
    private readonly Channel<PublishDiagnosticsParams> outbox = Channel.CreateUnbounded<PublishDiagnosticsParams>();

    private readonly Lock gate = new();
    private readonly Dictionary<string, OpenDocument> documents = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ActiveProject> projects = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The versions of the client start again when a file is opened again, but the workspace needs growing ones.</summary>
    private int revision;

    /// <param name="workspace">Analyzes the projects.</param>
    /// <param name="matcher">Associates the steps with their definitions.</param>
    /// <param name="watch">Starts to watch a folder, as <see cref="FolderWatcher"/> does.</param>
    /// <param name="pause">How long the user must stop typing before the validation.</param>
    /// <param name="log">Receives messages without any text of the user.</param>
    public EditorSession(
        AnalysisWorkspace workspace,
        IStepMatcher matcher,
        Func<string, Action<string, bool>, Action, IDisposable> watch,
        TimeSpan pause,
        TextWriter log)
    {
        this.workspace = workspace;
        problems = new ProblemFinder(matcher, new CaseCatalog());
        this.watch = watch;
        this.pause = pause;
        this.log = log;
    }

    /// <summary>The diagnostics to send, in order.</summary>
    public ChannelReader<PublishDiagnosticsParams> Outbox => outbox.Reader;

    public void Open(string uri, int version, string text)
    {
        if (DocumentUris.ToFeaturePath(uri) is not { } path)
        {
            return;
        }

        string? project = ProjectLocator.Find(path);
        lock (gate)
        {
            documents[path] = new OpenDocument(uri, version, text, project);
            if (project is not null)
            {
                Note(path, text);
                Schedule(Activate(project), pause);
            }
        }
    }

    public void Change(string uri, int version, string text)
    {
        lock (gate)
        {
            if (Find(uri) is not { } found)
            {
                return;
            }

            documents[found.Path] = found.Document with { Version = version, Text = text };
            if (found.Document.Project is { } project)
            {
                Note(found.Path, text);
                Schedule(projects[project], pause);
            }
        }
    }

    /// <summary>Validates at once. The project may use TalosStep since the file was opened.</summary>
    public void Save(string uri)
    {
        lock (gate)
        {
            if (Find(uri) is not { } found)
            {
                return;
            }

            if (found.Document.Project is { } project)
            {
                Schedule(projects[project], TimeSpan.Zero);
            }
            else
            {
                Open(uri, found.Document.Version, found.Document.Text);
            }
        }
    }

    public void Close(string uri)
    {
        lock (gate)
        {
            if (Find(uri) is not { } found)
            {
                return;
            }

            documents.Remove(found.Path);
            if (found.Document.Project is not { } project)
            {
                return;
            }

            Note(found.Path, null);
            Publish(found.Document.Uri, null, []);
            if (documents.Values.Any(document => IsSame(document.Project, project)))
            {
                Schedule(projects[project], pause);
            }
            else
            {
                Deactivate(projects[project]);
            }
        }
    }

    /// <summary>Returns the text of an open feature of a TalosStep project, or null.</summary>
    public string? TextOf(string uri)
    {
        lock (gate)
        {
            return Find(uri) is { Document: { Project: not null } document } ? document.Text : null;
        }
    }

    /// <summary>Returns the version of an open feature, or null for any other file.</summary>
    public int? VersionOf(string uri)
    {
        lock (gate)
        {
            return Find(uri)?.Document.Version;
        }
    }

    /// <summary>Reads a file again before the next answer.</summary>
    public void Refresh(string path) => workspace.Refresh(path);

    /// <summary>
    /// Uses the C# text of the editor, which the protocol does not send to a server for feature files. A null text means that the file on
    /// disk is the current one.
    /// </summary>
    public void ChangeSources(IEnumerable<DocumentChange> changes)
    {
        lock (gate)
        {
            foreach (DocumentChange change in changes.Where(change => change.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)))
            {
                Note(change.Path, change.Text);
            }

            foreach (ActiveProject project in projects.Values)
            {
                Schedule(project, pause);
            }
        }
    }

    /// <summary>Answers with the newest text. The result is the default value for a file that is not of a TalosStep project.</summary>
    public async Task<T?> AskAsync<T>(
        string uri, Func<ProjectSnapshot, FeatureDocument, T?> answer, CancellationToken cancellationToken)
    {
        (string Path, OpenDocument Document)? found;
        lock (gate)
        {
            found = Find(uri);
        }

        if (found is not { Document.Project: { } project } open)
        {
            return default;
        }

        try
        {
            ProjectSnapshot snapshot = await workspace.ReadAsync(project, cancellationToken).ConfigureAwait(false);
            return snapshot.Find(open.Path) is { } document ? answer(snapshot, document) : default;
        }
        catch (EngineException exception)
        {
            Report(exception);
            return default;
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            lifetime.Cancel();
            foreach (ActiveProject project in projects.Values)
            {
                project.Watcher?.Dispose();
            }

            projects.Clear();
            documents.Clear();
            outbox.Writer.TryComplete();
        }
    }

    /// <summary>Handles a change on disk. The text in an editor wins over the one on disk.</summary>
    internal void OnDiskChange(string project, string path, bool isListChange)
    {
        DiskChange change = ProjectLocator.Classify(project, path, isListChange);
        lock (gate)
        {
            if (change == DiskChange.None || documents.ContainsKey(path) || !projects.TryGetValue(project, out ActiveProject? active))
            {
                return;
            }

            if (change == DiskChange.File)
            {
                workspace.Refresh(path);
            }
            else
            {
                workspace.Close(project);
            }

            Schedule(active, pause);
        }
    }

    /// <summary>Reads the whole project again, because some changes on disk are unknown.</summary>
    internal void OnChangesLost(string project)
    {
        lock (gate)
        {
            if (projects.TryGetValue(project, out ActiveProject? active))
            {
                workspace.Close(project);
                Schedule(active, pause);
            }
        }
    }

    private static bool IsSame(string? project, string other) => string.Equals(project, other, StringComparison.OrdinalIgnoreCase);

    private static Diagnostic Convert(EditorProblem problem) => new(
        problem.Range,
        problem.Severity switch
        {
            DiagnosticSeverity.Error => 1,
            DiagnosticSeverity.Warning => 2,
            _ => 3,
        },
        problem.Code,
        "TalosStep",
        problem.Message,
        [.. problem.Related.Select(place => new RelatedInformation(new Location(DocumentUris.FromPath(place.Path), place.Range), place.Message))]);

    private (string Path, OpenDocument Document)? Find(string uri) =>
        DocumentUris.ToFeaturePath(uri) is { } path && documents.TryGetValue(path, out OpenDocument? document) ? (path, document) : null;

    private void Note(string path, string? text) =>
        workspace.Change([new DocumentChange { Path = path, Version = ++revision, Text = text }]);

    private void Publish(string uri, int? version, IReadOnlyList<Diagnostic> diagnostics) =>
        outbox.Writer.TryWrite(new PublishDiagnosticsParams(uri, version, diagnostics));

    private ActiveProject Activate(string project)
    {
        if (!projects.TryGetValue(project, out ActiveProject? active))
        {
            active = new ActiveProject(project, Watch(project));
            projects.Add(project, active);
        }

        return active;
    }

    private IDisposable? Watch(string project)
    {
        try
        {
            return watch(
                Path.GetDirectoryName(project)!,
                (path, isListChange) => OnDiskChange(project, path, isListChange),
                () => OnChangesLost(project));
        }
        catch (IOException exception)
        {
            // The system limits the number of watched folders. Changes then only count after the file is opened.
            Report(exception);
            return null;
        }
    }

    private void Deactivate(ActiveProject project)
    {
        projects.Remove(project.File);
        project.Watcher?.Dispose();
        project.Turn++;
        PublishSources(project, ImmutableDictionary<string, ImmutableArray<EditorProblem>>.Empty);
        workspace.Close(project.File);
    }

    /// <summary>Starts a validation. It gives up when another one starts before its end, so an old result is never sent.</summary>
    private void Schedule(ActiveProject project, TimeSpan delay) => _ = ValidateAsync(project, ++project.Turn, delay);

    private async Task ValidateAsync(ActiveProject project, int turn, TimeSpan delay)
    {
        try
        {
            // The caller holds the lock, so the work must continue on another thread.
            await Task.Delay(delay, lifetime.Token).ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
            if (!IsCurrent(project, turn))
            {
                return;
            }

            // The read is not canceled by the next change. It keeps what it loaded, so typing cannot delay the first analysis forever.
            ProjectSnapshot snapshot = await workspace.ReadAsync(project.File, lifetime.Token).ConfigureAwait(false);
            await project.Gate.WaitAsync(lifetime.Token).ConfigureAwait(false);
            try
            {
                Validate(project, turn, snapshot);
            }
            finally
            {
                project.Gate.Release();
            }
        }
        catch (OperationCanceledException)
        {
            // The session ended.
        }
        catch (Exception exception)
        {
            // Last barrier of a background task. The type is enough, because a message can have text of the user.
            Report(exception);
            Clear(project, turn);
        }
    }

    private void Validate(ActiveProject project, int turn, ProjectSnapshot snapshot)
    {
        List<(OpenDocument Document, Diagnostic[] Diagnostics)> results = [];
        foreach (OpenDocument document in OpenIn(project))
        {
            if (!IsCurrent(project, turn))
            {
                return;
            }

            if (snapshot.Find(DocumentUris.ToFeaturePath(document.Uri)!) is { } feature)
            {
                results.Add((document, [.. problems.Find(snapshot, feature, lifetime.Token).Select(Convert)]));
            }
        }

        ImmutableDictionary<string, ImmutableArray<EditorProblem>>? unused = project.Unused.Find(snapshot, lifetime.Token);
        lock (gate)
        {
            if (project.Turn != turn)
            {
                return;
            }

            foreach ((OpenDocument document, Diagnostic[] diagnostics) in results)
            {
                Publish(document.Uri, document.Version, diagnostics);
            }

            // Without a result, the last one stays. It would only flicker while the user types.
            if (unused is not null)
            {
                PublishSources(project, unused);
            }
        }
    }

    private void Clear(ActiveProject project, int turn)
    {
        OpenDocument[] open = OpenIn(project);
        lock (gate)
        {
            if (project.Turn == turn)
            {
                foreach (OpenDocument document in open)
                {
                    Publish(document.Uri, document.Version, []);
                }

                PublishSources(project, ImmutableDictionary<string, ImmutableArray<EditorProblem>>.Empty);
            }
        }
    }

    private bool IsCurrent(ActiveProject project, int turn)
    {
        lock (gate)
        {
            return project.Turn == turn;
        }
    }

    private OpenDocument[] OpenIn(ActiveProject project)
    {
        lock (gate)
        {
            return [.. documents.Values.Where(document => IsSame(document.Project, project.File))];
        }
    }

    private void PublishSources(ActiveProject project, ImmutableDictionary<string, ImmutableArray<EditorProblem>> unused)
    {
        foreach (string path in project.Sources.Where(path => !unused.ContainsKey(path)))
        {
            Publish(DocumentUris.FromPath(path), null, []);
        }

        foreach ((string path, ImmutableArray<EditorProblem> items) in unused)
        {
            Publish(DocumentUris.FromPath(path), null, [.. items.Select(Convert)]);
        }

        project.Sources = [.. unused.Keys];
    }

    private void Report(Exception exception) => log.WriteLine($"The analysis failed: {exception.GetType().Name}.");

    private sealed record OpenDocument(string Uri, int Version, string Text, string? Project);

    private sealed class ActiveProject(string file, IDisposable? watcher)
    {
        public string File => file;

        public IDisposable? Watcher => watcher;

        /// <summary>Changes with every validation, so an older one knows that it must stop.</summary>
        public int Turn { get; set; }

        /// <summary>Only one validation at a time uses <see cref="Unused"/>.</summary>
        public SemaphoreSlim Gate { get; } = new(1, 1);

        public UnusedDefinitions Unused { get; } = new();

        /// <summary>The C# files that have diagnostics in the client.</summary>
        public ImmutableArray<string> Sources { get; set; } = [];
    }
}
