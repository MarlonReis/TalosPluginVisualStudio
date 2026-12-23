using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Live;

/// <summary>Turns the events of one attempt into the steps and the lifecycle of a case. The same events always give the same answer.</summary>
public static class LiveCaseBuilder
{
    private static readonly HashSet<string> _checks = new(StringComparer.Ordinal) { "Display", "Missing", "Enabled", "Value" };
    private static readonly LiveState[] _worstFirst = [LiveState.Failed, LiveState.Running, LiveState.Unknown];
    private static readonly HashSet<string> _goodStates = new(StringComparer.Ordinal) { "Passed", "Ready", "Started", "Exited", "ForcedExit" };

    /// <summary>True when the events have the end of the attempt and none is missing.</summary>
    public static bool IsComplete(IReadOnlyList<LiveEvent> events) =>
        events.Count > 0 && events[^1].Type == LiveEventKind.AttemptFinished && events[^1].Sequence == events.Count;

    /// <summary>Builds the case.</summary>
    /// <param name="runId">The run of the extension.</param>
    /// <param name="outline">The steps of the feature.</param>
    /// <param name="events">Each event once, in the order of its number. Some can be missing.</param>
    /// <param name="isOpen">True while more events can arrive.</param>
    public static LiveCase Build(string runId, CaseOutline outline, IReadOnlyList<LiveEvent> events, bool isOpen)
    {
        LiveEvent? end = events.LastOrDefault(item => item.Type == LiveEventKind.AttemptFinished);
        bool isRunning = isOpen && end is null;
        IReadOnlyList<LiveProcess> processes = Processes(events);
        CaseOutcome? outcome = end is null ? null : OutcomeOf(end.State);
        return new LiveCase
        {
            RunId = runId,
            CaseId = outline.CaseId,
            Title = outline.Title,
            IsFinished = end is not null,
            Outcome = outcome,
            Cause = end?.Cause ?? processes.FirstOrDefault(item => item.IsFirstFailure)?.Cause,
            EvidenceFolder = end?.Manifest is { } manifest && Path.IsPathFullyQualified(manifest) ? Path.GetDirectoryName(manifest) : null,
            Steps = Steps(outline, Commands(events, isRunning), outcome == CaseOutcome.Passed),
            Processes = processes,
        };
    }

    private static CaseOutcome OutcomeOf(string? status) => status switch
    {
        "Passed" => CaseOutcome.Passed,
        "Cancelled" => CaseOutcome.Cancelled,
        _ => CaseOutcome.Failed,
    };

    private static List<(LiveEvent Event, LiveCommand Command)> Commands(IReadOnlyList<LiveEvent> events, bool isRunning)
    {
        IGrouping<int, LiveEvent>[] groups =
        [
            .. events.Where(item => item.Type is LiveEventKind.StepStarted or LiveEventKind.StepFinished)
                .GroupBy(item => item.Order).OrderBy(group => group.Key),
        ];
        return
        [
            .. groups.Select((group, index) =>
            {
                LiveEvent last = group.Last();
                LiveEvent first = group.First();
                bool isDone = last.Type == LiveEventKind.StepFinished;
                LiveState state = isDone ? last.State == "Passed" ? LiveState.Passed : LiveState.Failed
                    : isRunning && index == groups.Length - 1 ? LiveState.Running
                    : LiveState.Unknown;
                string operation = last.Operation ?? string.Empty;
                return (last, new LiveCommand
                {
                    Order = group.Key,
                    Operation = operation,
                    Selector = last.Selector ?? string.Empty,
                    IsCheck = _checks.Contains(operation),
                    State = state,
                    Failure = state == LiveState.Failed ? last.State : null,
                    StartedUtc = first.Utc.UtcDateTime,
                    DurationMs = last.DurationMs,
                    LimitMs = first.LimitMs,
                });
            }),
        ];
    }

    private static List<LiveStep> Steps(CaseOutline outline, List<(LiveEvent Event, LiveCommand Command)> commands, bool hasPassed)
    {
        string file = Path.GetFileName(outline.FeaturePath);
        Dictionary<int, int> places = outline.Steps.Select((step, index) => (step.Position.Line, index)).ToDictionary(pair => pair.Line, pair => pair.index);
        ILookup<int, LiveCommand> owners = commands.ToLookup(
            item => item.Event.Line is { } line && file.Equals(item.Event.Source, StringComparison.OrdinalIgnoreCase) && places.TryGetValue(line, out int index)
                ? index
                : outline.Steps.Length,
            item => item.Command);

        // A step without commands passed when a later one started.
        bool IsReached(int index) => outline.Steps.Index().Skip(index).Any(item => owners.Contains(item.Index));
        List<LiveStep> steps =
        [
            .. outline.Steps.Select((step, index) => Sum(owners[index], hasPassed || IsReached(index)) with
            {
                Keyword = step.Keyword,
                Text = step.Text,
                Position = step.Position,
                Definition = step.Definition,
            }),
        ];

        // A test written in C# can add commands that belong to no step of the feature.
        if (owners[outline.Steps.Length].Any())
        {
            steps.Add(Sum(owners[outline.Steps.Length], true));
        }

        return steps;
    }

    private static LiveStep Sum(IEnumerable<LiveCommand> commands, bool isReached)
    {
        LiveCommand[] all = [.. commands];
        return new LiveStep
        {
            Keyword = string.Empty,
            Text = string.Empty,
            Commands = all,
            DurationMs = all.Sum(item => item.DurationMs),
            State = _worstFirst.Where(state => all.Any(item => item.State == state))
                .FirstOrDefault(isReached ? LiveState.Passed : LiveState.NotRun),
        };
    }

    private static List<LiveProcess> Processes(IReadOnlyList<LiveEvent> events)
    {
        List<LiveProcess> result = [];
        bool hasFailure = false;
        foreach (LiveEvent item in events)
        {
            if (item.Type == LiveEventKind.StepFinished)
            {
                hasFailure |= item.State != "Passed";
            }

            if (item.Type != LiveEventKind.Lifecycle || !Enum.TryParse(item.Phase, out LifecyclePhase phase) || !Enum.IsDefined(phase))
            {
                continue;
            }

            string state = item.State ?? string.Empty;
            string? cause = item.Cause ?? (phase != LifecyclePhase.Application ? null
                : state == "ForcedExit" ? "ApplicationForcedExit"
                : state == "Exited" && item.ExitCode != 0 ? "ApplicationFailed"
                : null);
            bool isFailure = cause is not null || !_goodStates.Contains(state);
            LiveProcess process = new()
            {
                Phase = phase,
                Order = item.Order,
                FileName = item.FileName,
                State = state,
                ProcessId = item.ProcessId,
                DurationMs = item.DurationMs,
                ExitCode = item.ExitCode,
                Cause = cause,
                IsFailure = isFailure,
                IsFirstFailure = isFailure && !hasFailure,
            };
            hasFailure |= isFailure;

            // The application reports its start and its end. The later one replaces the first.
            int known = result.FindIndex(other => other.Phase == phase && other.Order == item.Order);
            if (known < 0)
            {
                result.Add(process);
            }
            else
            {
                result[known] = process;
            }
        }

        return result;
    }
}
