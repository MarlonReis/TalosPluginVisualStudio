using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using TalosStep.Gherkin;
using TalosStep.Ide.Engine.Features;

namespace TalosStep.Ide.Engine.Editor;

/// <summary>A feature with the exact place of its parts. Lines start at 0, as in an editor.</summary>
internal sealed class EditorDocument(FeatureDocument document)
{
    /// <summary>The same rule as <c>CaseExpander</c>: a tag with this form is the ID of the case.</summary>
    private static readonly Regex _caseTag = new(@"(?<!\S)@([A-Za-z]+-\d+)(?!\S)", RegexOptions.CultureInvariant);

    private static readonly Regex _step = new(@"^\s*\S+\s+(.*?)\s*$", RegexOptions.CultureInvariant);

    private static readonly Regex _language = new(@"^\s*#\s*language\s*:\s*(.*?)\s*$", RegexOptions.CultureInvariant);

    public FeatureDocument Feature => document;

    public EditorText Text { get; } = new(document.Text);

    public FeatureLines Lines { get; } = new(document.Text);

    public static bool IsCaseTag(string name) => _caseTag.IsMatch("@" + name);

    /// <summary>The line without the spaces around it. A blank line gives the last line with text before it.</summary>
    public TextRange Content(int line)
    {
        while (line > 0 && string.IsNullOrWhiteSpace(Lines[line]))
        {
            line--;
        }

        string text = Lines[line];
        return Text.RangeOf(line, text.Length - text.TrimStart().Length, Math.Max(text.TrimEnd().Length, text.Length - text.TrimStart().Length));
    }

    /// <summary>The sentence of a step, without its keyword.</summary>
    public TextRange Sentence(int line) => GroupOrLine(_step, line);

    /// <summary>The code of the dialect.</summary>
    public TextRange Language(int line) => GroupOrLine(_language, line);

    /// <summary>The place that gives the ID to the case of a scenario header or of an examples row.</summary>
    public TextRange CaseId(int line)
    {
        if (Lines.Kind(line) == TokenKind.Row)
        {
            int column = TableCells.Values(Lines[HeaderOf(line)]).IndexOf("caseId");
            return column < 0 ? Content(line) : Cell(line, column);
        }

        IEnumerable<int> above = Enumerable.Range(0, line).Reverse()
            .TakeWhile(index => Lines.Kind(index) == TokenKind.Tags || Lines.IsIgnored(index))
            .Reverse();
        foreach (int index in above)
        {
            if (Lines.Kind(index) == TokenKind.Tags && _caseTag.Match(Lines[index]) is { Success: true } match)
            {
                return Text.RangeOf(index, match.Index, match.Index + match.Length);
            }
        }

        return Content(line);
    }

    /// <summary>The first use of a placeholder in a step or in the parts below it.</summary>
    public TextRange Placeholder(int line, string name)
    {
        string text = $"<{name}>";
        return Enumerable.Range(0, Lines.Count).Skip(line)
            .TakeWhile(index => index == line || IsPartOfStep(index))
            .Select(index => (Line: index, Column: Lines[index].IndexOf(text, StringComparison.Ordinal)))
            .Where(place => place.Column >= 0)
            .Select(place => Text.RangeOf(place.Line, place.Column, place.Column + text.Length))
            .DefaultIfEmpty(Content(line))
            .First();
    }

    /// <summary>The line of the feature header, or the first line of the file.</summary>
    public int Header => Enumerable.Range(0, Lines.Count).FirstOrDefault(line => Lines.Kind(line) == TokenKind.Feature);

    private bool IsPartOfStep(int line) =>
        Lines.IsInDocString(line) || Lines.IsIgnored(line) || Lines.Kind(line) == TokenKind.Row;

    private TextRange Cell(int line, int column)
    {
        Range cell = TableCells.Split(Lines[line])[column];
        return Text.RangeOf(line, cell.Start.Value, cell.End.Value);
    }

    /// <summary>The first row of the table that has the line.</summary>
    private int HeaderOf(int line)
    {
        int header = line;
        for (int index = line; Lines.IsIgnored(index) || Lines.Kind(index) == TokenKind.Row; index--)
        {
            header = Lines.Kind(index) == TokenKind.Row ? index : header;
        }

        return header;
    }

    private TextRange GroupOrLine(Regex expression, int line)
    {
        Group group = expression.Match(Lines[line]).Groups[1];
        return group.Length == 0 ? Content(line) : Text.RangeOf(line, group.Index, group.Index + group.Length);
    }
}
