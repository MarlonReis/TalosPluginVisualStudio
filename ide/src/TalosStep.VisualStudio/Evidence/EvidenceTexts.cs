using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using TalosStep.Ide.Protocol;
using TalosStep.VisualStudio.Live;
using TalosStep.VisualStudio.Navigation;
using TalosStep.VisualStudio.Resources;

namespace TalosStep.VisualStudio.Evidence;

/// <summary>The sentences of the evidence window.</summary>
internal static class EvidenceTexts
{
    private static readonly HashSet<string> _videoStates = new(StringComparer.Ordinal) { "Disabled", "Retained", "Discarded", "Unavailable" };

    /// <summary>The command as the user writes it in C#.</summary>
    public static string Command(EvidenceStep step) => LiveTexts.Command(new LiveCommand { Order = step.Order, Operation = step.Operation, Selector = step.Selector });

    public static string State(EvidenceStep step) => step.State == "Passed" ? Strings.Passed : LiveTexts.Failure(step.State);

    /// <summary>The outcome of the framework in the language of the user.</summary>
    public static string Outcome(string outcome) => outcome switch
    {
        "Passed" => Strings.Passed,
        "Cancelled" => Strings.Cancelled,
        "TimedOut" => Strings.EvidenceTimedOut,
        _ => Strings.Failed,
    };

    public static string Explain(EvidenceStatus status) => Strings.Get("Evidence" + status);

    /// <summary>Everything that is known about one step. What the check found is not known, so the text points to the picture.</summary>
    public static string Details(EvidenceStep step, EvidenceAttempt attempt) => Lines(
        step.Sentence,
        Command(step),
        State(step),
        step.LimitMs is { } limit
            ? UsageText.Format(Strings.EvidenceDurationOfLimit, LiveTexts.Seconds(step.DurationMs), LiveTexts.Seconds(limit))
            : LiveTexts.Seconds(step.DurationMs),
        step.Expected is { } expected ? UsageText.Format(Strings.EvidenceExpected, expected) : null,
        step.State != "Passed" ? Strings.EvidenceFoundInPicture : null,
        attempt.ExampleLine is { } line ? UsageText.Format(Strings.EvidenceExample, line) : null);

    /// <summary>The versions, the recording and what the framework warned about.</summary>
    public static string Facts(EvidenceAttempt attempt) => Lines(
        [
            attempt.DateUtc is { } date ? date.ToLocalTime().ToString("g", CultureInfo.CurrentCulture) : null,
            attempt.Version is { } version ? UsageText.Format(Strings.EvidenceVersion, version) : null,
            attempt.Revision is { } revision ? UsageText.Format(Strings.EvidenceRevision, revision) : null,
            attempt.HasFeatureChanged == true ? Strings.EvidenceFeatureChanged : null,
            attempt.VideoState is { } state && _videoStates.Contains(state) ? Strings.Get("Video" + state) : null,
            attempt.DroppedFrames > 0 ? UsageText.Format(Strings.EvidenceDropped, attempt.DroppedFrames) : null,
            .. attempt.Warnings,
            .. attempt.Problems.Select(problem => UsageText.Format(Strings.Get("Fault" + problem.Kind), problem.File)),
        ]);

    /// <summary>A text to share. It has no path, no value and no selector.</summary>
    public static string Summary(EvidenceAttempt attempt, EvidenceStep? step) => Lines(
        $"{attempt.CaseId}: {Outcome(attempt.Outcome)}",
        step is null ? null : UsageText.Format(
            Strings.EvidenceSummaryStep, step.Order, step.Operation, step.State, LiveTexts.Seconds(step.DurationMs)),
        step is { Source: { } source, Line: { } line } ? $"{Path.GetFileName(source)}:{line}" : null);

    /// <summary>What the comparison says about one line.</summary>
    public static string Difference(EvidencePair pair) => pair.Kind switch
    {
        PairKind.Added => Strings.EvidenceOnlyHere,
        PairKind.Removed => Strings.EvidenceOnlyPassed,
        PairKind.OtherState => Strings.EvidenceOtherState + ", " + Signed(pair.DifferenceMs!.Value),
        _ => Signed(pair.DifferenceMs!.Value),
    };

    /// <summary>Why the passed run has no picture, and what it can still compare.</summary>
    public static string Passed(EvidenceComparison comparison) => comparison.Passed switch
    {
        null when comparison.PassedStatus == EvidenceStatus.Missing => Strings.EvidenceNoPassed,
        null => Strings.EvidencePassedUnreadable,
        { VideoPath: null, Pictures.Count: 0 } => Strings.EvidencePassedNoPicture,
        _ => string.Empty,
    };

    public static string Size(long bytes) => bytes < 1024 * 1024
        ? UsageText.Format("{0:0.#} KB", bytes / 1024.0)
        : UsageText.Format("{0:0.#} MB", bytes / (1024.0 * 1024));

    private static string Signed(double milliseconds) => (milliseconds < 0 ? "-" : "+") + LiveTexts.Seconds(Math.Abs(milliseconds));

    private static string Lines(params string?[] lines) => string.Join(Environment.NewLine, lines.Where(line => !string.IsNullOrEmpty(line)));
}
