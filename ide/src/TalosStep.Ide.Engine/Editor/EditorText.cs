using System;
using System.Collections.Generic;

namespace TalosStep.Ide.Engine.Editor;

/// <summary>A place in the text of an editor. Both numbers start at 0, and a character is one UTF-16 unit.</summary>
public readonly record struct TextPosition(int Line, int Character);

/// <summary>A part of a text. The end is not included.</summary>
public readonly record struct TextRange(TextPosition Start, TextPosition End);

/// <summary>
/// Converts places between the framework and an editor. The framework also ends a line at a form feed and at the Unicode line
/// separators, but an editor only does at CR, LF and CRLF.
/// </summary>
public sealed class EditorText
{
    private readonly string text;

    /// <summary>The lines of the framework.</summary>
    private readonly List<Range> lines = [];

    /// <summary>The offset where each line of the editor starts.</summary>
    private readonly List<int> editorLines = [0];

    public EditorText(string text)
    {
        this.text = text;
        int start = text.Length - text.TrimStart('\uFEFF').Length;
        for (int index = start; index < text.Length; index++)
        {
            char current = text[index];
            if (current is not ('\n' or '\r' or '\f' or '\u0085' or '\u2028' or '\u2029'))
            {
                continue;
            }

            lines.Add(start..index);
            if (current == '\r' && index + 1 < text.Length && text[index + 1] == '\n')
            {
                index++;
            }

            start = index + 1;
            if (text[index] is '\n' or '\r')
            {
                editorLines.Add(start);
            }
        }

        lines.Add(start..text.Length);
    }

    /// <summary>Converts a part of one line of the framework. All numbers start at 0.</summary>
    public TextRange RangeOf(int line, int start, int end)
    {
        int offset = lines[line].Start.Value;
        return new TextRange(PositionOf(offset + start), PositionOf(offset + end));
    }

    /// <summary>The whole line of the framework, without its ending.</summary>
    public TextRange RangeOf(int line) => new(PositionOf(lines[line].Start.Value), PositionOf(lines[line].End.Value));

    /// <summary>
    /// Finds the line and the column of the framework, both from 0. A place after the end of a line means its end, as the protocol of
    /// language servers says.
    /// </summary>
    public (int Line, int Column) Locate(TextPosition position)
    {
        int editorLine = Math.Clamp(position.Line, 0, editorLines.Count - 1);
        int first = editorLines[editorLine];
        int last = editorLine + 1 < editorLines.Count ? editorLines[editorLine + 1] - 1 : text.Length;
        int offset = (int)Math.Clamp(first + (long)position.Character, first, last);

        // The first line starts after the byte order mark, so no line may start before the offset.
        int line = Math.Max(0, lines.FindLastIndex(range => range.Start.Value <= offset));
        Range found = lines[line];
        return (line, Math.Clamp(offset, found.Start.Value, found.End.Value) - found.Start.Value);
    }

    /// <summary>The text of a range that <see cref="RangeOf(int, int, int)"/> or <see cref="PositionOf"/> gave.</summary>
    internal string Slice(TextRange range) => text[OffsetOf(range.Start)..OffsetOf(range.End)];

    /// <summary>Converts a place in the whole text.</summary>
    internal TextPosition PositionOf(int offset)
    {
        int index = editorLines.BinarySearch(offset);
        int line = index >= 0 ? index : ~index - 1;
        return new TextPosition(line, offset - editorLines[line]);
    }

    private int OffsetOf(TextPosition position) => editorLines[position.Line] + position.Character;
}
