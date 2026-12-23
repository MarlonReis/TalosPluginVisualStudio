using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TalosStep.Ide.Engine.Live;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Host.Running;

/// <summary>
/// Receives the events of one run and shows its cases on the board. The test program connects to a named pipe of the current user. Whatever
/// happens to that connection, the test and its result stay the same.
/// </summary>
internal sealed class LiveSession : IAsyncDisposable
{
    /// <summary>A run with more cases shows only the ones that sent something.</summary>
    internal const int MostWaiting = 50;

    /// <summary>One line is far smaller. A longer one is not from the framework.</summary>
    internal const int LongestLine = 64 * 1024;

    private readonly Lock gate = new();
    private readonly CancellationTokenSource stop = new();
    private readonly string runId;
    private readonly RunBoard board;
    private readonly int mostEvents;
    private readonly Dictionary<string, State> cases;
    private readonly Task listening;

    /// <param name="runId">The run of the extension.</param>
    /// <param name="outlines">Its cases.</param>
    /// <param name="board">Shows the cases.</param>
    /// <param name="mostEvents">A case with more events is completed from its files.</param>
    public LiveSession(string runId, ImmutableArray<CaseOutline> outlines, RunBoard board, int mostEvents = 20_000)
    {
        (this.runId, this.board, this.mostEvents) = (runId, board, mostEvents);
        cases = outlines.ToDictionary(outline => outline.CaseId, outline => new State(outline), StringComparer.OrdinalIgnoreCase);
        PipeName = "talosstep-" + Guid.NewGuid().ToString("N")[..16];

        // The pipe must exist before the test program starts.
        listening = ListenAsync(CreatePipe());
        if (cases.Count <= MostWaiting)
        {
            foreach (State item in cases.Values)
            {
                Show(item);
            }
        }
    }

    /// <summary>The value of <c>TALOSSTEP_EVENTS_PIPE</c> for the test program.</summary>
    public string PipeName { get; }

    /// <summary>Adds the results of the run. A case with missing events is completed from its evidence files.</summary>
    public void Finish(IEnumerable<CaseRun> results)
    {
        lock (gate)
        {
            foreach (CaseRun result in results)
            {
                State item = cases[result.CaseId];
                item.Result = result;
                if (item.Events.Count == 0 && cases.Count > MostWaiting)
                {
                    continue;
                }

                if (!LiveCaseBuilder.IsComplete([.. item.Events.Values]))
                {
                    item.View = item.Events.Count == 0 && item.View == LiveView.Waiting ? LiveView.Unavailable : LiveView.Lost;
                    item.Evidence = result.EvidenceFolder is { } folder ? EvidenceReader.Read(folder, result.CaseId, item.Attempt) : null;
                }

                Show(item);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await stop.CancelAsync().ConfigureAwait(false);
        await listening.ConfigureAwait(false);
        stop.Dispose();
    }

    /// <summary>Adds one event. An event that is repeated or that belongs to another case or attempt changes nothing.</summary>
    internal void Receive(LiveEvent value)
    {
        lock (gate)
        {
            if (!cases.TryGetValue(value.Attempt.CaseId, out State? item) || item.Result is not null || item.OldAttempts.Contains(value.Attempt))
            {
                return;
            }

            if (item.Attempt != value.Attempt)
            {
                if (item.Attempt is { } old)
                {
                    if (value.Type != LiveEventKind.AttemptStarted)
                    {
                        return;
                    }

                    item.OldAttempts.Add(old);
                    item.Events.Clear();
                }

                item.Attempt = value.Attempt;
            }

            if (item.Events.Count < mostEvents && item.Events.TryAdd(value.Sequence, value))
            {
                item.View = LiveView.Live;
                Show(item);
            }
        }
    }

    private NamedPipeServerStream CreatePipe() =>
        new(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    private async Task ListenAsync(NamedPipeServerStream first)
    {
        // A long selection starts the test program more than once, and each start connects again.
        NamedPipeServerStream? pipe = first;
        try
        {
            while (true)
            {
                await using (pipe.ConfigureAwait(false))
                {
                    await pipe.WaitForConnectionAsync(stop.Token).ConfigureAwait(false);
                    await ReadAsync(pipe).ConfigureAwait(false);
                }

                Lose();
                pipe = CreatePipe();
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or IOException)
        {
            // The run ended, or the system refused the pipe. The evidence files complete the view.
        }
    }

    private async Task ReadAsync(NamedPipeServerStream pipe)
    {
        byte[] buffer = new byte[LongestLine];
        int used = 0;
        while (used < buffer.Length && await pipe.ReadAsync(buffer.AsMemory(used), stop.Token).ConfigureAwait(false) is > 0 and int count)
        {
            used += count;
            int start = 0;
            for (int end; (end = Array.IndexOf(buffer, (byte)'\n', start, used - start)) >= 0; start = end + 1)
            {
                if (LiveEvent.Parse(buffer.AsSpan(start, end - start)) is { } value)
                {
                    Receive(value);
                }
            }

            buffer.AsSpan(start, used - start).CopyTo(buffer);
            used -= start;
        }
    }

    /// <summary>The connection ended. A case that was running has no more live data.</summary>
    private void Lose()
    {
        lock (gate)
        {
            foreach (State item in cases.Values.Where(item => item.View == LiveView.Live && item.Events.Values.Last().Type != LiveEventKind.AttemptFinished))
            {
                item.View = LiveView.Lost;
                Show(item);
            }
        }
    }

    private void Show(State item)
    {
        LiveEvent[] events = [.. item.Evidence ?? [.. item.Events.Values]];
        LiveCase built = LiveCaseBuilder.Build(runId, item.Outline, events, item.View == LiveView.Live && item.Result is null);
        board.Set(built with
        {
            View = item.View,
            IsFromEvidence = item.Evidence is not null,

            // The result of the test wins over the one of the attempt, because the test can check more after it.
            IsFinished = item.Result is not null || built.IsFinished,
            Outcome = item.Result?.Outcome ?? built.Outcome,
            EvidenceFolder = item.Result?.EvidenceFolder ?? built.EvidenceFolder,
        });
    }

    private sealed class State(CaseOutline outline)
    {
        public CaseOutline Outline { get; } = outline;

        public SortedList<long, LiveEvent> Events { get; } = [];

        public HashSet<LiveAttempt> OldAttempts { get; } = [];

        public LiveAttempt? Attempt { get; set; }

        public LiveView View { get; set; }

        public CaseRun? Result { get; set; }

        public ImmutableArray<LiveEvent>? Evidence { get; set; }
    }
}
