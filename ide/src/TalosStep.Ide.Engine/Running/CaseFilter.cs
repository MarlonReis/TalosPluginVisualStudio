using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;

namespace TalosStep.Ide.Engine.Running;

/// <summary>Writes the filter that selects cases by their category, in as many commands as Windows needs.</summary>
public static class CaseFilter
{
    /// <summary>
    /// The longest command that Windows accepts has 32,767 characters. <c>dotnet run</c> starts a second command with the path of the test
    /// program and the same options, so this leaves room for the longest path that Windows accepts without a special setting.
    /// </summary>
    public const int LongestCommand = 32_767 - 1024;

    private const string Prefix = "TestCategory=";
    private const string Special = @"\()&|=!~";

    /// <summary>The characters that one argument adds to a command, with quotation marks and escapes in the worst case.</summary>
    public static int LengthOf(string argument) => argument.Length + argument.Count(letter => letter is '"' or '\\') + 3;

    /// <summary>Returns one filter for each command.</summary>
    /// <param name="caseIds">The cases, already found in the project.</param>
    /// <param name="usedLength">The length of the rest of the command.</param>
    /// <param name="longestCommand">See <see cref="LongestCommand"/>.</param>
    public static ImmutableArray<(string Filter, ImmutableArray<string> CaseIds)> Split(
        IEnumerable<string> caseIds, int usedLength, int longestCommand = LongestCommand)
    {
        List<(string, ImmutableArray<string>)> result = [];
        StringBuilder filter = new();
        List<string> group = [];
        int room = longestCommand - usedLength;
        foreach (string id in caseIds)
        {
            string term = Prefix + Escape(id);
            if (group.Count > 0 && LengthOf(filter.ToString()) + LengthOf(term) + 1 > room)
            {
                result.Add((filter.ToString(), [.. group]));
                filter.Clear();
                group.Clear();
            }

            filter.Append(group.Count > 0 ? "|" : string.Empty).Append(term);
            group.Add(id);
        }

        result.Add((filter.ToString(), [.. group]));
        return [.. result];
    }

    /// <summary>A control character has no meaning in an ID and could hide what a command does.</summary>
    public static bool IsValid(string caseId) => !string.IsNullOrWhiteSpace(caseId) && !caseId.Any(char.IsControl);

    private static string Escape(string text)
    {
        StringBuilder result = new(text.Length);
        foreach (char letter in text)
        {
            result.Append(Special.Contains(letter, StringComparison.Ordinal) ? "\\" : string.Empty).Append(letter);
        }

        return result.ToString();
    }
}
