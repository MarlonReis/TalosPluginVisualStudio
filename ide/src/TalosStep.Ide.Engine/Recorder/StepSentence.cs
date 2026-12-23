using System;
using System.Collections.Generic;
using System.Linq;
using TalosStep.Ide.Engine.Inspection;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Recorder;

/// <summary>Writes a command as a Gherkin sentence. The words are the ones of the project template, so its definitions can serve them.</summary>
internal static class StepSentence
{
    /// <summary>The scope comes first. At the end, the pattern <c>I click "(.+)"</c> would read it as part of the name of the control.</summary>
    public static string Of(RecordedStep step)
    {
        string control = Quote(step.Selector);
        string text = step.Command switch
        {
            TestCommand.Click => $"I click {control}",
            TestCommand.Fill => $"I fill {control} with {ValueOf(step, "test")}",
            TestCommand.Select => $"I select {Quote(step.Argument ?? CommandCode.Placeholder)} in {control}",
            TestCommand.SetChecked => $"I {(step.Argument == "false" ? "clear" : "check")} {control}",
            TestCommand.Scroll => $"I scroll {control} to {step.Argument} percent",
            TestCommand.ShouldDisplay => $"I see {control}",
            TestCommand.ShouldNotDisplay => $"I do not see {control}",
            TestCommand.ShouldHaveValue => $"{control} has {ValueOf(step, "expected")}",
            _ => $"{control} is enabled",
        };
        return string.Concat(step.Scopes.Select(scope => $"in {(scope.IsDialog ? "the dialog " : string.Empty)}{Quote(scope.Selector)}, ")) + text;
    }

    /// <summary>The keyword of each step. A check starts a <c>Then</c>, and the next action starts another <c>When</c>.</summary>
    public static IEnumerable<string> KeywordsOf(IReadOnlyList<RecordedStep> steps) => steps.Select((step, index) =>
        index > 0 && CommandCatalog.IsCheck(steps[index - 1].Command) == CommandCatalog.IsCheck(step.Command) ? "And"
        : CommandCatalog.IsCheck(step.Command) ? "Then"
        : "When");

    /// <summary>A sentence has one line.</summary>
    public static string OneLine(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string Quote(string text) => $"\"{OneLine(text)}\"";

    private static string ValueOf(RecordedStep step, string kind) => step switch
    {
        { IsSecret: true } => "the secret value",
        { Argument: { } text } => Quote(text),
        _ => $"the {kind} value",
    };
}
