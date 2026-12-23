using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Host.Running;

/// <summary>Keeps the state of the runs and lets a client wait for the next change.</summary>
/// <param name="longestOutput">How many lines stay for a client that is late.</param>
/// <param name="finishedRuns">How many finished runs stay.</param>
/// <param name="liveCases">How many cases with their steps stay.</param>
/// <param name="start">The number before the first change.</param>
internal sealed class RunBoard(int longestOutput = 2000, int finishedRuns = 20, int liveCases = 100, long start = 0)
{
    private readonly Lock gate = new();
    private readonly List<(long Number, RunInfo Run)> runs = [];
    private readonly List<(long Number, LiveCase Case)> live = [];
    private readonly Queue<(long Number, string Line)> output = [];
    private TaskCompletionSource changed = NewSignal();
    private long number = start;

    /// <summary>Adds a run or replaces its state.</summary>
    public void Set(RunInfo run)
    {
        lock (gate)
        {
            runs.RemoveAll(item => item.Run.Id == run.Id);
            runs.Add((++number, run));
            int extra = runs.Count(item => item.Run.State == RunState.Finished) - finishedRuns;
            runs.RemoveAll(item => item.Run.State == RunState.Finished && extra-- > 0);
            Signal();
        }
    }

    /// <summary>Adds a case or replaces its steps.</summary>
    public void Set(LiveCase item)
    {
        lock (gate)
        {
            live.RemoveAll(other => other.Case.RunId == item.RunId && other.Case.CaseId == item.CaseId);
            live.Add((++number, item));
            if (live.Count > liveCases)
            {
                live.RemoveAt(0);
            }

            Signal();
        }
    }

    public void Write(string line)
    {
        lock (gate)
        {
            output.Enqueue((++number, line));
            if (output.Count > longestOutput)
            {
                output.Dequeue();
            }

            Signal();
        }
    }

    /// <summary>Returns what changed after a number. It waits until there is something.</summary>
    public async Task<RunChangesResult> WaitAsync(long after, CancellationToken cancellationToken)
    {
        while (true)
        {
            Task next;
            lock (gate)
            {
                if (number > after)
                {
                    return new RunChangesResult
                    {
                        Number = number,
                        Runs = [.. runs.Where(item => item.Number > after).Select(item => item.Run)],
                        OpenRuns = [.. runs.Where(item => item.Run.State != RunState.Finished).Select(item => item.Run.Id)],
                        Live = [.. live.Where(item => item.Number > after).Select(item => item.Case)],
                        Output = [.. output.Where(item => item.Number > after).Select(item => item.Line)],
                    };
                }

                next = changed.Task;
            }

            await next.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private void Signal()
    {
        changed.TrySetResult();
        changed = NewSignal();
    }
}
