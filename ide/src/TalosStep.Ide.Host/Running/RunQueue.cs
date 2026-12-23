using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TalosStep.Ide.Engine;
using TalosStep.Ide.Engine.Evidence;
using TalosStep.Ide.Engine.Live;
using TalosStep.Ide.Engine.Matching;
using TalosStep.Ide.Engine.Results;
using TalosStep.Ide.Engine.Running;
using TalosStep.Ide.Engine.Settings;
using TalosStep.Ide.Engine.Workspace;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Host.Running;

/// <summary>Runs one request at a time, because the tests use the only mouse and keyboard.</summary>
/// <param name="runner">Runs the cases.</param>
/// <param name="history">Keeps the results.</param>
/// <param name="board">Shows the state.</param>
/// <param name="folder">The folder that receives one folder for each run.</param>
/// <param name="matcher">Finds the definition of each step.</param>
/// <param name="readProject">Returns the current state of a project.</param>
/// <param name="findProject">Returns the project of a file, or null.</param>
internal sealed class RunQueue(
    ICaseRunner runner,
    RunHistory history,
    RunBoard board,
    string folder,
    IStepMatcher matcher,
    Func<string, CancellationToken, Task<ProjectSnapshot>> readProject,
    Func<string, string?> findProject) : IAsyncDisposable
{
    private readonly Lock gate = new();
    private readonly LinkedList<Entry> entries = [];
    private Task worker = Task.CompletedTask;
    private bool isClosed;

    /// <summary>Checks the cases and puts the run in the queue.</summary>
    /// <exception cref="EngineException">A case does not exist or the project has none.</exception>
    public async Task<RunInfo> StartAsync(RunRequest request, CancellationToken cancellationToken)
    {
        string? projectFile = request.ProjectFile ?? (request.FeaturePath is { } path ? findProject(path) : null);
        ProjectSnapshot project = await readProject(
            projectFile ?? throw new EngineException(ProtocolErrorCodes.InvalidDocument, "No project has this file."), cancellationToken).ConfigureAwait(false);
        HashSet<string> known = new(CaseSelection.Find(project, request.FeaturePath, request.Line), StringComparer.OrdinalIgnoreCase);
        ImmutableArray<string> ids = [.. (request.CaseIds.Count == 0 ? known.AsEnumerable() : request.CaseIds).Distinct(StringComparer.OrdinalIgnoreCase)];
        if (ids.Length == 0 || !ids.All(id => known.Contains(id) && CaseFilter.IsValid(id)))
        {
            throw new EngineException(ProtocolErrorCodes.InvalidCase, "The project does not have one of the cases.");
        }

        RunInfo info = new()
        {
            Id = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..6],
            ProjectFile = project.ProjectFile,
            CaseIds = ids,
            IsDebug = request.IsDebug,
            State = RunState.Queued,
            StartedUtc = DateTime.UtcNow,
            FixedVideo = request.KeepsVideo
                ? KeptVideo.FindFixed(project.Sources, cancellationToken)
                : [],
            FixedLimits = request.IsDebug ? DebugLimits.FindFixed(project.Sources, cancellationToken) : [],
        };
        ImmutableArray<CaseOutline> outlines = CaseOutline.Read(project, ids, matcher, cancellationToken);
        ImmutableDictionary<string, string> features = outlines.ToImmutableDictionary(
            item => item.CaseId, item => EvidenceDescriber.HashOf(project.Find(item.FeaturePath)!.Text), StringComparer.OrdinalIgnoreCase);
        string? revision = GitRevision.Read(Path.GetDirectoryName(project.ProjectFile)!);
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(isClosed, this);
            entries.AddLast(new Entry(info, outlines) { KeepsVideo = request.KeepsVideo, Features = features, Revision = revision });
            board.Set(info);
            if (entries.Count == 1)
            {
                worker = Task.Run(WorkAsync, CancellationToken.None);
            }
        }

        return info;
    }

    /// <summary>Asks a run to end, or takes it out of the queue.</summary>
    /// <returns>False when the run already ended.</returns>
    public bool Stop(string runId)
    {
        Entry? entry;
        lock (gate)
        {
            entry = entries.FirstOrDefault(item => item.Info.Id == runId);
        }

        // The callbacks of the token use the lock, so nobody may cancel inside it.
        entry?.Stop.Cancel();
        return entry is not null;
    }

    /// <summary>Stops everything and waits, so that no process stays without an owner.</summary>
    public async ValueTask DisposeAsync()
    {
        Entry[] open;
        lock (gate)
        {
            isClosed = true;
            open = [.. entries];
        }

        foreach (Entry entry in open)
        {
            entry.Stop.Cancel();
        }

        await worker.ConfigureAwait(false);
    }

    private async Task WorkAsync()
    {
        // The run stays in the queue until it ends, so a later start only creates a new worker when this one has nothing left.
        for (Entry? entry = First(); entry is not null; entry = Next(entry))
        {
            await RunAsync(entry).ConfigureAwait(false);
        }
    }

    private Entry First()
    {
        lock (gate)
        {
            return entries.First!.Value;
        }
    }

    private Entry? Next(Entry finished)
    {
        lock (gate)
        {
            entries.Remove(finished);
            return entries.First?.Value;
        }
    }

    private async Task RunAsync(Entry entry)
    {
        if (entry.Stop.IsCancellationRequested)
        {
            // It never started, so the results from before stay.
            Finish(entry, Report(entry.Info, RunOutcome.Cancelled, CaseOutcome.Cancelled));
            return;
        }

        RunReport report;
        await using LiveSession live = new(entry.Info.Id, entry.Outlines, board);
        try
        {
            report = await runner.RunAsync(
                new RunOrder(entry.Info.ProjectFile, [.. entry.Info.CaseIds], entry.Info.IsDebug, Path.Combine(folder, "runs", entry.Info.Id)) { EventPipe = live.PipeName, KeepsVideo = entry.KeepsVideo },
                new Observer(this, board, entry),
                entry.Stop.Token).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // A failure of one run must not end the queue. The type is enough, because a message can hold data of the user.
            board.Write($"The run failed: {exception.GetType().Name}.");
            report = Report(entry.Info, RunOutcome.Incomplete, CaseOutcome.Unknown);
        }

        live.Finish(report.Cases);
        history.Add(report.Cases.Select(item => new HistoryEntry(
            entry.Info.ProjectFile, item.CaseId, item.Outcome, report.StartedUtc, item.DurationMs, item.EvidenceFolder)
        {
            Revision = entry.Revision,
            FeatureHash = entry.Features.GetValueOrDefault(item.CaseId),
        }));
        Finish(entry, report);
    }

    private void Finish(Entry entry, RunReport report) => Update(entry, info => info with
    {
        State = RunState.Finished,
        Outcome = report.Outcome,
        StartedUtc = report.StartedUtc,
        DurationMs = (DateTime.UtcNow - report.StartedUtc).TotalMilliseconds,
        Cases = report.Cases,
        Debugger = null,
        LeftProcesses = report.LeftProcesses,
    });

    private static RunReport Report(RunInfo info, RunOutcome outcome, CaseOutcome result) =>
        new(outcome, DateTime.UtcNow, [.. info.CaseIds.Select(id => new CaseRun(id, result, 0))], []);

    private void Update(Entry entry, Func<RunInfo, RunInfo> change)
    {
        lock (gate)
        {
            entry.Info = change(entry.Info);
            board.Set(entry.Info);
        }
    }

    private sealed class Entry(RunInfo info, ImmutableArray<CaseOutline> outlines)
    {
        public ImmutableArray<CaseOutline> Outlines { get; } = outlines;

        public bool KeepsVideo { get; init; }

        /// <summary>The content of the feature of each case, when the user started the run.</summary>
        public required ImmutableDictionary<string, string> Features { get; init; }

        public string? Revision { get; init; }

        public RunInfo Info { get; set; } = info;

        /// <summary>It has no timer, so it needs no disposal and a late stop is harmless.</summary>
        public CancellationTokenSource Stop { get; } = new();
    }

    private sealed class Observer(RunQueue queue, RunBoard board, Entry entry) : IRunObserver
    {
        public void OnState(RunState state, DebugTarget? debugger = null) =>
            queue.Update(entry, info => info with { State = state, Debugger = debugger });

        public void OnOutput(string line) => board.Write(line);
    }
}
