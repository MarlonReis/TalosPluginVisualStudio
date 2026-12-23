using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis.CSharp;

namespace TalosStep.Ide.Engine.Editing;

/// <summary>How a generated definition names its step.</summary>
public enum DefinitionStyle
{
    /// <summary>The exact sentence.</summary>
    Sentence,

    /// <summary>A regular expression, with the numbers and quoted texts as an argument.</summary>
    Pattern,
}

/// <summary>A step without definition.</summary>
/// <param name="Text">The sentence after the placeholders were replaced.</param>
/// <param name="HasTable">True when a data table follows it.</param>
/// <param name="HasDocument">True when a Doc String follows it.</param>
internal sealed record MissingStep(string Text, bool HasTable, bool HasDocument);

/// <summary>Writes the C# of a definition. The body always throws, so a step that nobody wrote never passes.</summary>
/// <param name="name">Returns how to write a type, from its namespace and its name.</param>
/// <param name="unit">One level of indentation.</param>
internal sealed class DefinitionWriter(Func<string, string, string> name, string unit)
{
    private const string TableNote = "The first row is the header.";

    /// <summary>Returns the lines of the call, from the dot to the closing parenthesis.</summary>
    public IEnumerable<string> Write(MissingStep step, SentencePattern? pattern) =>
        pattern is null ? WriteSentence(step) : WritePattern(step, pattern);

    private static string Quote(string text) => SymbolDisplay.FormatLiteral(text, quote: true);

    private IEnumerable<string> WriteSentence(MissingStep step)
    {
        string start = $".Define({Quote(step.Text)}, (context, step) =>";
        List<string> body = [];
        if (step.HasTable)
        {
            body.Add("// " + TableNote);
            body.Add("var table = step.Table;");
        }

        if (step.HasDocument)
        {
            body.Add($"var document = {Document()};");
        }

        return body.Count == 0 ? [$"{start} {Throw(step)})"] : [start, .. Block(body, step, string.Empty)];
    }

    private IEnumerable<string> WritePattern(MissingStep step, SentencePattern pattern)
    {
        string[] values = [.. pattern.Values.Select((kind, index) => Convert(kind, $"match.Groups[{index + 1}].Value"))];
        List<string> parts = [.. pattern.Values.Select((kind, index) => $"{(kind == ValueKind.Text ? "Text" : "Number")}{index + 1}: {values[index]}")];
        if (step.HasTable)
        {
            parts.Add("Table: step.Table");
        }

        if (step.HasDocument)
        {
            parts.Add("Document: " + Document());
        }

        // A tuple needs at least two parts.
        string argument = parts.Count == 1 ? values[0] : $"({string.Join(", ", parts)})";
        string first = $".Define(@\"{pattern.Pattern.Replace("\"", "\"\"", StringComparison.Ordinal)}\",";
        string convert = $"{unit}(match, step) => {argument},";
        string execute = $"{unit}(context, {(parts.Count == 1 ? "value" : "values")}, token) =>";
        return step.HasTable
            ? [first, convert, execute, .. Block(["// " + TableNote, "var table = values.Table;"], step, unit)]
            : [first, convert, $"{execute} {Throw(step)})"];
    }

    private IEnumerable<string> Block(IEnumerable<string> body, MissingStep step, string indent) =>
        [indent + "{", .. body.Append(Throw(step) + ";").Select(line => indent + unit + line), indent + "})"];

    private string Throw(MissingStep step) => $"throw new {name("System", "NotImplementedException")}({Quote(step.Text)})";

    private string Document() =>
        $"step.Document?.Text ?? throw new {name("System", "FormatException")}(\"The step needs a Doc String.\")";

    private string Convert(ValueKind kind, string value)
    {
        string? type = kind switch
        {
            ValueKind.Integer => "int",
            ValueKind.Long => "long",
            ValueKind.Decimal => "decimal",
            _ => null,
        };
        return type is null ? value : $"{type}.Parse({value}, {name("System.Globalization", "CultureInfo")}.InvariantCulture)";
    }
}
