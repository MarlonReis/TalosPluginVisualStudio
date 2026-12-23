using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis.CSharp;
using TalosStep.Ide.Engine.Definitions;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Recorder;

/// <summary>Writes one command in C#. Every text of the screen becomes a literal, so it cannot become code.</summary>
internal static class CommandCode
{
    /// <summary>What a text has until the user writes it.</summary>
    public const string Placeholder = "TODO";

    public static string Quote(string text) => SymbolDisplay.FormatLiteral(text, quote: true);

    /// <summary>Returns the call from the dot to the last parenthesis.</summary>
    /// <param name="step">The command.</param>
    /// <param name="value">The expression of a text.</param>
    /// <param name="isFree">Tells if a name can be used for a lambda parameter.</param>
    public static string Write(RecordedStep step, string value, Func<string, bool> isFree)
    {
        List<string> names = [];
        foreach (ScreenScope scope in step.Scopes)
        {
            string name = scope.IsDialog ? "dialog" : "panel";
            names.Add(Enumerable.Range(1, int.MaxValue).Select(number => number == 1 ? name : name + number)
                .First(item => isFree(item) && !names.Contains(item)));
        }

        string call = $".{step.Command}({Quote(step.Selector)}{ArgumentOf(step, value)})";
        for (int index = names.Count - 1; index >= 0; index--)
        {
            ScreenScope scope = step.Scopes[index];
            call = $".{(scope.IsDialog ? "InDialog" : "Within")}({Quote(scope.Selector)}, {names[index]} => {names[index]}{call})";
        }

        return call;
    }

    /// <summary>The expression of a text that has no constant.</summary>
    public static string ValueOf(RecordedStep step) => Quote(step.Argument ?? Placeholder);

    /// <summary>
    /// The statement that gives a text its name. A password only comes from the environment, so that nobody writes it in the code.
    /// </summary>
    public static string Declare(RecordedStep step, string name, Func<string, string, string> typeName) => step.IsSecret
        ? $"string {name} = {typeName("System", "Environment")}.GetEnvironmentVariable({Quote(VariableOf(step))}) ?? throw new {typeName("System", "InvalidOperationException")}({Quote($"Set the environment variable {VariableOf(step)}.")});"
        : $"const string {name} = {ValueOf(step)};{(step.Argument is null ? " // TODO: Write the test value." : string.Empty)}";

    /// <summary>A name such as <c>fullNameText</c>.</summary>
    public static string NameOf(RecordedStep step, ISet<string> used)
    {
        string[] words = [.. SuiteNames.TypeName(step.Control).Split('_', StringSplitOptions.RemoveEmptyEntries).Append(step.IsSecret ? "Secret" : "Text")];
        string name = string.Concat(words.Select((word, index) =>
            (index == 0 ? char.ToLowerInvariant(word[0]) : char.ToUpperInvariant(word[0])) + word[1..]));
        name = char.IsDigit(name[0]) ? "_" + name : name;
        string unique = Enumerable.Range(1, int.MaxValue).Select(number => number == 1 ? name : name + number).First(item => !used.Contains(item));
        used.Add(unique);
        return unique;
    }

    private static string VariableOf(RecordedStep step) =>
        "TALOSSTEP_" + string.Join('_', new string([.. step.Control.Select(letter => char.IsAsciiLetterOrDigit(letter) ? char.ToUpperInvariant(letter) : ' ')])
            .Split(' ', StringSplitOptions.RemoveEmptyEntries).DefaultIfEmpty("SECRET"));

    private static string ArgumentOf(RecordedStep step, string value) => step.Command switch
    {
        TestCommand.Fill or TestCommand.ShouldHaveValue => ", " + value,
        TestCommand.Select => ", " + Quote(step.Argument ?? Placeholder),
        TestCommand.SetChecked => step.Argument == "false" ? ", false" : string.Empty,
        TestCommand.Scroll => ", " + (int.TryParse(step.Argument, out int percent) ? Math.Clamp(percent, 0, 100) : 100),
        _ => string.Empty,
    };
}
