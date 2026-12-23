using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using TalosStep.Ide.Engine.Definitions;

namespace TalosStep.Ide.Engine.Editor;

/// <summary>
/// The text to insert for a pattern. It understands the usual parts of a step pattern. Then the pattern itself must accept the
/// result, so a mistake here only means that the pattern counts as complex.
/// </summary>
internal sealed class StepSnippet
{
    private static readonly Regex _quantifier = new(@"\G(?:([*+?])|\{(\d{1,2})(?:,\d*)?\})\??", RegexOptions.CultureInvariant);
    private static readonly Regex _groupName = new(@"\G\((?:\?:|\?<(\w+)>|\?'(\w+)'|(?!\?))", RegexOptions.CultureInvariant);

    private StepSnippet(string label, string snippet)
    {
        Label = label;
        Snippet = snippet;
    }

    /// <summary>The sentence with the name of each value, such as <c>I submit {1} file</c>.</summary>
    public string Label { get; }

    /// <summary>The same sentence in the snippet format of the language server protocol.</summary>
    public string Snippet { get; }

    /// <summary>Returns null when the pattern is too complex.</summary>
    public static StepSnippet? TryCreate(string pattern, StepPattern expression)
    {
        if (Reader.Read(pattern) is not { } parts || expression.Match(string.Concat(parts.Select(part => part.Sample))) != PatternResult.Match)
        {
            return null;
        }

        StringBuilder label = new();
        StringBuilder snippet = new();
        int field = 0;
        foreach (Part part in parts)
        {
            if (part.IsField)
            {
                field++;
                label.Append(CultureInfo.InvariantCulture, $"{{{part.Name ?? part.Sample}}}");
                snippet.Append(CultureInfo.InvariantCulture, $"${{{field}:{Escape(part.Sample)}}}");
            }
            else
            {
                label.Append(part.Sample);
                snippet.Append(Escape(part.Sample));
            }
        }

        return new StepSnippet(label.ToString(), snippet.ToString());
    }

    /// <summary>The text that every accepted sentence starts with, as far as it can be read.</summary>
    public static string LiteralStart(string pattern) => Reader.ReadStart(pattern);

    private static string Escape(string text) => text
        .Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("$", "\\$", StringComparison.Ordinal)
        .Replace("}", "\\}", StringComparison.Ordinal);

    /// <param name="Sample">A text that fits.</param>
    /// <param name="IsField">True when the user should change the text.</param>
    /// <param name="Name">The name of the group, or null.</param>
    private sealed record Part(string Sample, bool IsField, string? Name = null);

    private sealed class Reader(string pattern)
    {
        /// <summary>Fits most classes. When it can repeat freely, a word is easier to read.</summary>
        private const string AnyCharacter = "x";

        private readonly List<Part> parts = [];
        private int index;

        /// <summary>True when the last part accepts only its own text.</summary>
        private bool isExact = true;

        public static ImmutableArray<Part>? Read(string pattern)
        {
            Reader reader = new(pattern);
            while (reader.index < pattern.Length)
            {
                if (!reader.TryReadPart())
                {
                    return null;
                }
            }

            return [.. reader.parts];
        }

        public static string ReadStart(string pattern)
        {
            Reader reader = new(pattern);
            while (reader.index < pattern.Length && reader.TryReadPart() && reader.isExact)
            {
            }

            // An alternative at the top level makes even the first words optional.
            return SplitAlternatives(pattern).Count > 1
                ? string.Empty
                : string.Concat(reader.parts.TakeWhile(part => !part.IsField).Select(part => part.Sample));
        }

        /// <summary>Splits at each <c>|</c> outside groups and classes.</summary>
        private static List<string> SplitAlternatives(string text)
        {
            List<string> result = [];
            int depth = 0;
            int start = 0;
            for (int position = 0; position < text.Length; position++)
            {
                switch (text[position])
                {
                    case '\\':
                        position++;
                        break;
                    case '[':
                        position = EndOfClass(text, position);
                        break;
                    case '(':
                        depth++;
                        break;
                    case ')':
                        depth--;
                        break;
                    case '|' when depth == 0:
                        result.Add(text[start..position]);
                        start = position + 1;
                        break;
                }
            }

            result.Add(text[start..]);
            return result;
        }

        /// <summary>The index of the closing bracket. The caller only sends patterns that .NET accepts, so there is one.</summary>
        private static int EndOfClass(string text, int start)
        {
            // A bracket right after the start, or after the negation, is a normal character.
            int position = start + (text[start + 1] == '^' ? 3 : 2);
            while (text[position] != ']')
            {
                position += text[position] == '\\' ? 2 : 1;
            }

            return position;
        }

        private static int EndOfGroup(string text, int start)
        {
            int depth = 0;
            for (int position = start; ; position++)
            {
                switch (text[position])
                {
                    case '\\':
                        position++;
                        break;
                    case '[':
                        position = EndOfClass(text, position);
                        break;
                    case '(':
                        depth++;
                        break;
                    case ')' when --depth == 0:
                        return position;
                }
            }
        }

        private bool TryReadPart()
        {
            char current = pattern[index];
            switch (current)
            {
                case '^' when index == 0:
                case '$' when index == pattern.Length - 1:
                    index++;
                    return true;
                case '|' or '^' or '$':
                    return false;
                case '\\':
                    return TryReadEscape();
                case '.':
                    index++;
                    return AddRepeated(AnyCharacter, isField: true);
                case '[':
                    int end = EndOfClass(pattern, index) + 1;
                    string sample = SampleOf(pattern[index..end]);
                    index = end;
                    return AddRepeated(sample, isField: true);
                case '(':
                    return TryReadGroup();
                default:
                    index++;
                    return AddRepeated(current.ToString(), isField: false);
            }
        }

        private static string SampleOf(string characters) =>
            characters.StartsWith("[^", StringComparison.Ordinal) ? AnyCharacter
            : characters.Contains("0-9", StringComparison.Ordinal) || characters.Contains("\\d", StringComparison.Ordinal) ? "1"
            : characters.Contains("A-Z", StringComparison.Ordinal) && !characters.Contains("a-z", StringComparison.Ordinal) ? "A"
            : "a";

        private bool TryReadEscape()
        {
            char escaped = pattern[index + 1];
            index += 2;
            return escaped switch
            {
                'd' => AddRepeated("1", isField: true),
                'w' or 'S' or 'D' => AddRepeated(AnyCharacter, isField: true),
                's' => AddRepeated(" ", isField: false),
                _ => !char.IsAsciiLetterOrDigit(escaped) && AddRepeated(escaped.ToString(), isField: false),
            };
        }

        private bool TryReadGroup()
        {
            Match opening = _groupName.Match(pattern, index);
            if (!opening.Success)
            {
                return false;
            }

            int end = EndOfGroup(pattern, index);
            string inside = SplitAlternatives(pattern[(index + opening.Length)..end])[0];
            if (Read(inside) is not { } inner)
            {
                return false;
            }

            index = end + 1;
            string? name = opening.Groups[1].Success ? opening.Groups[1].Value
                : opening.Groups[2].Success ? opening.Groups[2].Value
                : null;
            return AddRepeated(string.Concat(inner.Select(part => part.Sample)), isField: true, name);
        }

        /// <summary>Applies the quantifier. An optional part is left out, except a value that may be empty, such as <c>.*</c>.</summary>
        private bool AddRepeated(string sample, bool isField, string? name = null)
        {
            Match quantifier = _quantifier.Match(pattern, index);
            index += quantifier.Length;
            isExact = !isField && quantifier.Length == 0;
            bool hasFreeLength = quantifier.Groups[1].Length > 0;
            int times = quantifier.Groups[1].Value switch
            {
                "?" => 0,
                "*" => isField ? 1 : 0,
                _ => quantifier.Groups[2].Success ? int.Parse(quantifier.Groups[2].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture) : 1,
            };
            if (times > 0)
            {
                parts.Add(new Part(string.Concat(Enumerable.Repeat(sample == AnyCharacter && hasFreeLength ? "text" : sample, times)), isField, name));
            }

            return true;
        }
    }
}
