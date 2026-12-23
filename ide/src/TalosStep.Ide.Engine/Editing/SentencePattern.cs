using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace TalosStep.Ide.Engine.Editing;

/// <summary>The type of a value inside a sentence.</summary>
internal enum ValueKind
{
    Text,
    Integer,
    Long,
    Decimal,
}

/// <summary>A sentence whose quoted texts and numbers became groups of a regular expression.</summary>
/// <param name="Pattern">The regular expression. Everything outside the groups is escaped.</param>
/// <param name="Values">The type of each group, in order.</param>
internal sealed record SentencePattern(string Pattern, ImmutableArray<ValueKind> Values)
{
    /// <summary>
    /// A number that is part of a word, a code, a date, a time or a version is not a value. Neither is one that starts with extra
    /// zeros, because a conversion would lose them.
    /// </summary>
    private static readonly Regex _value = new(
        """
        "(?<text>[^"]*)"|(?<![\p{L}\p{Nd}_.,:/\-])(?<number>-?(?:0|[1-9][0-9]*)(?:\.[0-9]+)?)(?![\p{L}\p{Nd}_\-]|[.,:/]\p{Nd})
        """,
        RegexOptions.CultureInvariant);

    /// <summary>Unlike <c>Regex.Escape</c>, it keeps spaces readable. They have no special meaning in the patterns of the framework.</summary>
    private static readonly Regex _special = new(@"[\\*+?|{\[()^$.]", RegexOptions.CultureInvariant);

    /// <summary>Returns null when the sentence has no value.</summary>
    public static SentencePattern? TryCreate(string sentence)
    {
        StringBuilder pattern = new();
        ImmutableArray<ValueKind>.Builder values = ImmutableArray.CreateBuilder<ValueKind>();
        int start = 0;
        foreach (Match match in _value.Matches(sentence))
        {
            if (KindOf(match) is { } kind)
            {
                pattern.Append(Escape(sentence[start..match.Index])).Append(GroupOf(kind));
                values.Add(kind);
                start = match.Index + match.Length;
            }
        }

        return values.Count == 0 ? null : new SentencePattern(pattern.Append(Escape(sentence[start..])).ToString(), values.ToImmutable());
    }

    private static string Escape(string text) => _special.Replace(text, match => "\\" + match.Value);

    /// <summary>Returns null for a number that no type can hold.</summary>
    private static ValueKind? KindOf(Match match)
    {
        string number = match.Groups["number"].Value;
        return number.Length == 0 ? ValueKind.Text
            : int.TryParse(number, CultureInfo.InvariantCulture, out _) ? ValueKind.Integer
            : long.TryParse(number, CultureInfo.InvariantCulture, out _) ? ValueKind.Long
            : decimal.TryParse(number, CultureInfo.InvariantCulture, out _) ? ValueKind.Decimal
            : null;
    }

    private static string GroupOf(ValueKind kind) => kind switch
    {
        ValueKind.Text => "\"([^\"]*)\"",
        ValueKind.Decimal => @"(-?\d+(?:\.\d+)?)",
        _ => @"(-?\d+)",
    };
}
