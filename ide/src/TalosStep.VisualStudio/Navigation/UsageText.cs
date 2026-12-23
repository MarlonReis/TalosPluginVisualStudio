using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using TalosStep.Ide.Protocol;
using TalosStep.VisualStudio.Resources;

namespace TalosStep.VisualStudio.Navigation;

/// <summary>The short texts about usages and results.</summary>
internal static class UsageText
{
    /// <summary>For example "used by 5 cases | 4 passed, 1 failed". Without results it has only the count.</summary>
    public static string Of(DefinitionUsages definition)
    {
        string count = definition.Cases.Count == 1 ? Strings.UsedByOne : Format(Strings.UsedByMany, definition.Cases.Count);
        string results = Outcomes(definition.Cases.Select(item => item.Result?.Outcome));
        return results.Length == 0 ? count : $"{count} | {results}";
    }

    /// <summary>The sentence or pattern. A text that is made when the program runs is not known.</summary>
    public static string NameOf(DefinitionUsages definition) => definition.Definition.Text ?? Strings.UnknownSentence;

    /// <summary>All definitions of one method: the total, and one line for each definition.</summary>
    public static (string Text, string Detail) OfMethod(IReadOnlyList<DefinitionUsages> definitions)
    {
        // Two definitions can be used by the same case.
        IEnumerable<CaseUsage> cases = definitions.SelectMany(item => item.Cases).DistinctBy(item => (item.FeaturePath, item.CaseId, item.Line));
        DefinitionUsages total = new()
        {
            Definition = definitions[0].Definition,
            End = definitions[0].End,
            ContextType = definitions[0].ContextType,
            Cases = [.. cases],
        };
        return (Of(total), string.Join(Environment.NewLine, definitions.Select(item => $"{NameOf(item)}: {Of(item)}")));
    }

    /// <summary>
    /// The last results of one scenario, such as "passed, 1.2 s" or, for an outline, "4 passed, 1 failed, 3.5 s". It is empty when no case
    /// ran.
    /// </summary>
    public static string Of(IReadOnlyList<CaseResultInfo> results)
    {
        CaseResult[] known = [.. results.Select(item => item.Result).OfType<CaseResult>()];
        if (known.Length == 0)
        {
            return string.Empty;
        }

        string outcome = results.Count == 1 ? Name(known[0].Outcome) : Outcomes(known.Select(item => (CaseOutcome?)item.Outcome));
        string text = Format(Strings.ResultWithDuration, outcome, (known.Sum(item => item.DurationMs) / 1000).ToString("0.0", CultureInfo.CurrentCulture));
        return known.Any(item => item.IsOutdated) ? Format(Strings.Outdated, text) : text;
    }

    public static string Of(CaseResult? result) =>
        result is null ? Strings.NotRun : result.IsOutdated ? Format(Strings.Outdated, Name(result.Outcome)) : Name(result.Outcome);

    /// <summary>What an open run is doing, such as "in the queue".</summary>
    public static string Of(RunState state) => Strings.Get("State" + state);

    public static string Explain(RenameRefusal refusal) => Strings.Get("Refusal" + refusal);

    public static string Format(string text, params object[] values) => string.Format(CultureInfo.CurrentCulture, text, values);

    public static string Name(CaseOutcome outcome) => outcome switch
    {
        CaseOutcome.Passed => Strings.Passed,
        CaseOutcome.Failed => Strings.Failed,
        CaseOutcome.Cancelled => Strings.Cancelled,
        CaseOutcome.BuildFailed => Strings.BuildFailed,
        CaseOutcome.NotFound => Strings.NotFound,
        CaseOutcome.Unknown => Strings.UnknownResult,
        _ => Strings.Skipped,
    };

    public static string Outcomes(IEnumerable<CaseOutcome?> outcomes) => string.Join(", ", outcomes
        .OfType<CaseOutcome>()
        .GroupBy(outcome => outcome)
        .OrderBy(group => group.Key)
        .Select(group => $"{group.Count()} {Name(group.Key)}"));
}
