using System;
using System.Collections.Generic;
using System.Linq;
using TalosStep.Ide.Protocol;
using TalosStep.VisualStudio.InProc;
using TalosStep.VisualStudio.Navigation;
using TalosStep.VisualStudio.Resources;

namespace TalosStep.VisualStudio.Running;

/// <summary>One scenario of a feature with all its examples.</summary>
/// <param name="Line">The line of the scenario. The first line is 1.</param>
/// <param name="CaseIds">The cases, at least one.</param>
/// <param name="Mark">The icon.</param>
/// <param name="Text">The last result or what the run is doing. Empty when it never ran.</param>
internal sealed record ScenarioState(int Line, IReadOnlyList<string> CaseIds, RunMarkState Mark, string Text);

/// <summary>Joins the results and the open runs for the editor.</summary>
internal static class ScenarioStates
{
    public static IReadOnlyList<ScenarioState> Of(IReadOnlyList<CaseResultInfo> cases, Func<string, RunState?> stateOf) =>
    [
        .. cases.GroupBy(item => item.ScenarioLine).Select(scenario =>
        {
            CaseResultInfo[] items = [.. scenario];
            string[] ids = [.. items.Select(item => item.CaseId)];
            RunState?[] states = [.. ids.Select(stateOf).Where(state => state is not null)];
            return states.Length > 0
                ? new ScenarioState(scenario.Key, ids, RunMarkState.Running, UsageText.Of(states.Max()!.Value))
                : new ScenarioState(scenario.Key, ids, MarkOf(items), UsageText.Of(items));
        }),
    ];

    /// <summary>The icons of a file.</summary>
    public static RunMark[] MarksOf(IReadOnlyList<ScenarioState> scenarios) =>
    [
        .. scenarios.Select(scenario => new RunMark
        {
            Line = scenario.Line,
            State = scenario.Mark,
            Text = UsageText.Format(Strings.MarkRun, string.Join(", ", scenario.CaseIds), scenario.Text.Length == 0 ? Strings.NotRun : scenario.Text),
        }),
    ];

    private static RunMarkState MarkOf(CaseResultInfo[] cases)
    {
        CaseResult[] results = [.. cases.Select(item => item.Result).OfType<CaseResult>()];
        return results.Length == 0 ? RunMarkState.None
            : results.Any(item => item.Outcome == CaseOutcome.Failed) ? RunMarkState.Failed
            : results.Length < cases.Length || results.Any(item => item.IsOutdated || item.Outcome is not (CaseOutcome.Passed or CaseOutcome.Skipped)) ? RunMarkState.Unknown
            : results.Any(item => item.Outcome == CaseOutcome.Skipped) ? RunMarkState.Skipped
            : RunMarkState.Passed;
    }
}
