using System;
using System.Linq;
using TalosStep.Gherkin;

namespace TalosStep.Ide.Engine.Features;

/// <summary>
/// The lines of a broken file and what each one is. The kinds come from the lexer of the framework, one line at a time. Lines can be
/// blanked, never removed, so positions do not change. All indexes start at 0.
/// </summary>
internal sealed class FeatureLines
{
    private readonly string[] original;
    private readonly string[] current;
    private readonly TokenKind[] kinds;
    private readonly bool[] isInDocString;

    public FeatureLines(string text)
    {
        // The same normalization as the lexer.
        original = text.TrimStart('\uFEFF').ReplaceLineEndings("\n").Split('\n');
        current = [.. original];
        kinds = new TokenKind[original.Length];
        isInDocString = new bool[original.Length];
        for (int index = 0; index < original.Length; index++)
        {
            string line = original[index].Trim();
            kinds[index] = KindOf(line);
            if (kinds[index] == TokenKind.DocString)
            {
                int end = Array.FindIndex(original, index + 1, other => other.Trim() == line[..3]);
                Array.Fill(isInDocString, true, index, (end == -1 ? original.Length : end + 1) - index);
                while (index < end)
                {
                    kinds[++index] = TokenKind.DocString;
                }
            }
        }
    }

    public string Text => string.Join('\n', current);

    public int Count => original.Length;

    /// <summary>The line as written.</summary>
    public string this[int index] => original[index];

    public TokenKind Kind(int index) => kinds[index];

    /// <summary>True from the opening fence to the closing one, or to the end of the file when there is none.</summary>
    public bool IsInDocString(int index) => isInDocString[index];

    /// <summary>True for a blank line or a comment, which the framework ignores between two other lines.</summary>
    public bool IsIgnored(int index) => !isInDocString[index] && original[index].AsSpan().TrimStart() is [] or ['#', ..];

    public bool HasFeature => kinds.Contains(TokenKind.Feature);

    /// <summary>The column after the last character of the line.</summary>
    public int EndColumn(int index) => original[index].TrimEnd().Length + 1;

    /// <summary>The first line after <paramref name="index"/> that starts another declaration, or the end of the file.</summary>
    public int EndOfBlock(int index) => FindFrom(index + 1, kind => IsDeclaration(kind) || kind is TokenKind.Tags or TokenKind.Examples);

    /// <summary>
    /// Blanks what the parser refused at a line. Returns the lines that a missing part can affect, or null when nothing can be done.
    /// </summary>
    public Range? Remove(int index)
    {
        // An incomplete document is reported at the last line. Only tags without a declaration can be dropped there.
        if (current[index].Trim().Length == 0)
        {
            index = Array.FindLastIndex(current, index, line => !string.IsNullOrWhiteSpace(line));
            if (index < 0 || kinds[index] != TokenKind.Tags)
            {
                return null;
            }
        }

        int end = kinds[index] switch
        {
            TokenKind.DocString => EndOfDocString(index),
            TokenKind.Row when index == 0 || kinds[index - 1] != TokenKind.Row => FindFrom(index, kind => kind != TokenKind.Row),
            var kind when IsDeclaration(kind) || kind == TokenKind.Examples => EndOfBlock(index),
            _ => index + 1,
        };
        Array.Fill(current, string.Empty, index, end - index);

        if (original[index].TrimStart()[0] == '#')
        {
            // Without a known language, no keyword is reliable.
            return index == 0 ? 0..current.Length : index..end;
        }

        // Without its tags, the next declaration has another ID.
        return kinds[index] == TokenKind.Tags
            ? index..EndOfScenario(NextDeclaration(index))
            : index..Math.Max(end, EndOfScenario(index));
    }

    /// <summary>
    /// The first line after <paramref name="index"/> that is not part of the same scenario, background or header. The tags of the next
    /// declaration are not part of it.
    /// </summary>
    public int EndOfScenario(int index)
    {
        int end = NextDeclaration(index + 1);
        while (end > index && (kinds[end - 1] == TokenKind.Tags || original[end - 1].Trim().Length == 0))
        {
            end--;
        }

        return end;
    }

    private static bool IsDeclaration(TokenKind kind) =>
        kind is TokenKind.Feature or TokenKind.Rule or TokenKind.Background or TokenKind.Scenario or TokenKind.Outline;

    /// <summary>A table row and a tag may be broken, so the lexer cannot classify them. Comments and blank lines end as text.</summary>
    private static TokenKind KindOf(string line) => line switch
    {
        ['@', ..] => TokenKind.Tags,
        ['|', ..] => TokenKind.Row,
        ['"', '"', '"', ..] or ['`', '`', '`', ..] => TokenKind.DocString,
        [] or ['#', ..] => TokenKind.Text,
        _ => new FeatureLexer().Tokenize(new FeatureSource(string.Empty, line))[0].Kind,
    };

    /// <summary>The closing fence is included. Without one, the block ends at the next declaration.</summary>
    private int EndOfDocString(int index)
    {
        string fence = original[index].Trim()[..3];
        int close = Array.FindIndex(original, index + 1, line => line.Trim() == fence);
        return close == -1 ? EndOfBlock(index) : close + 1;
    }

    private int NextDeclaration(int start) => FindFrom(start, IsDeclaration);

    private int FindFrom(int start, Predicate<TokenKind> condition)
    {
        int found = Array.FindIndex(kinds, Math.Min(start, kinds.Length), condition);
        return found == -1 ? kinds.Length : found;
    }
}
