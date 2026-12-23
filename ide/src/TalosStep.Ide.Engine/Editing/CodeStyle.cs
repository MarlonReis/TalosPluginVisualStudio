using System.Linq;
using System.Text.RegularExpressions;

namespace TalosStep.Ide.Engine.Editing;

/// <summary>Follows the style that a file already has.</summary>
internal static class CodeStyle
{
    private const string DefaultUnit = "    ";

    private static readonly Regex _newLine = new(@"\r\n|\n|\r", RegexOptions.CultureInvariant);

    /// <summary>An indentation of one space only belongs to a block comment.</summary>
    private static readonly Regex _indent = new(@"^(?:\t|  +)(?=[^\s*])", RegexOptions.CultureInvariant | RegexOptions.Multiline);

    /// <summary>The first line ending of the text.</summary>
    public static string NewLineOf(string text) => _newLine.Match(text) is { Success: true } match ? match.Value : "\n";

    /// <summary>A tab, or the smallest number of spaces that starts a line.</summary>
    public static string UnitOf(string text) => _indent.Matches(text).Select(match => match.Value)
        .DefaultIfEmpty(DefaultUnit)
        .MinBy(value => value.Length)!;
}
