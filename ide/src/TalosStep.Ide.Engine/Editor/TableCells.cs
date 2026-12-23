using System;
using System.Collections.Immutable;
using TalosStep.Gherkin;

namespace TalosStep.Ide.Engine.Editor;

/// <summary>Finds where the cells of a table row are. Their values always come from the lexer of the framework.</summary>
internal static class TableCells
{
    /// <summary>Returns the place of each cell without the spaces around it, or an empty list when the row is not complete.</summary>
    public static ImmutableArray<Range> Split(string line)
    {
        ImmutableArray<Range>.Builder cells = ImmutableArray.CreateBuilder<Range>();
        int start = line.IndexOf('|') + 1;
        for (int index = start; index < line.Length; index++)
        {
            if (line[index] == '\\')
            {
                index++;
            }
            else if (line[index] == '|')
            {
                cells.Add(Trim(line, start, index));
                start = index + 1;
            }
        }

        return string.IsNullOrWhiteSpace(line[start..]) ? cells.ToImmutable() : [];
    }

    /// <summary>The values of a row, or an empty list when the row is not complete.</summary>
    public static ImmutableArray<string> Values(string line) => Split(line).IsEmpty
        ? []
        : new FeatureLexer().Tokenize(new FeatureSource(string.Empty, line))[0].Items;

    private static Range Trim(string line, int start, int end)
    {
        ReadOnlySpan<char> cell = line.AsSpan(start, end - start);
        int from = start + cell.Length - cell.TrimStart().Length;
        return from..Math.Max(from, start + cell.TrimEnd().Length);
    }
}
