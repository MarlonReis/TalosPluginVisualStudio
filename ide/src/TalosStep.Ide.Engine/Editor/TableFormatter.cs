using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using TalosStep.Gherkin;
using TalosStep.Ide.Engine.Features;

namespace TalosStep.Ide.Engine.Editor;

/// <summary>A text to replace.</summary>
public sealed record EditorEdit(TextRange Range, string NewText);

/// <summary>
/// Aligns the columns of each table. It only changes the spaces around the cells and before the row, which the framework ignores. A
/// table with a broken row stays as it is.
/// </summary>
public static class TableFormatter
{
    /// <summary>One edit for each row that changes. A second call after applying them returns none.</summary>
    public static ImmutableArray<EditorEdit> Format(string text)
    {
        EditorText editor = new(text);
        FeatureLines lines = new(text);
        ImmutableArray<EditorEdit>.Builder edits = ImmutableArray.CreateBuilder<EditorEdit>();
        List<int> table = [];
        for (int line = 0; line < lines.Count; line++)
        {
            if (lines.Kind(line) == TokenKind.Row && !lines.IsInDocString(line))
            {
                table.Add(line);
            }
            else if (!lines.IsIgnored(line))
            {
                Align(table);
            }
        }

        Align(table);
        return edits.ToImmutable();

        void Align(List<int> rows)
        {
            foreach ((int line, string row) in Rows(lines, rows).Where(item => item.Text != lines[item.Line]))
            {
                edits.Add(new EditorEdit(editor.RangeOf(line), row));
            }

            rows.Clear();
        }
    }

    private static IEnumerable<(int Line, string Text)> Rows(FeatureLines lines, List<int> rows)
    {
        string[][] cells = [.. rows.Select(line => TableCells.Split(lines[line]).Select(cell => lines[line][cell]).ToArray())];
        if (cells.Length == 0 || cells[0].Length == 0 || cells.Any(row => row.Length != cells[0].Length))
        {
            yield break;
        }

        string first = lines[rows[0]];
        string indent = first[..first.IndexOf('|', StringComparison.Ordinal)];
        int[] widths = [.. cells[0].Select((_, column) => cells.Max(row => Width(row[column])))];
        for (int index = 0; index < cells.Length; index++)
        {
            yield return (
                rows[index],
                $"{indent}| {string.Join(" | ", cells[index].Select((cell, column) => cell + new string(' ', widths[column] - Width(cell))))} |");
        }
    }

    /// <summary>Counts what the user sees as one character, so accents and emojis do not move the columns.</summary>
    private static int Width(string text) => new StringInfo(text).LengthInTextElements;
}
