using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace TalosStep.Ide.Engine.Projects;

/// <summary>The symbols that the .NET SDK adds during a build. An evaluation does not have them.</summary>
internal static class FrameworkSymbols
{
    private static readonly Regex _modernFramework = new(@"\Anet([5-9]|[1-9]\d)\.0(-windows)?", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private const int FirstVersion = 5;

    /// <param name="framework">A name such as <c>net10.0-windows10.0.19041.0</c>. Older kinds of framework give no symbol.</param>
    public static ImmutableArray<string> For(string framework)
    {
        Match match = _modernFramework.Match(framework);
        if (!match.Success)
        {
            return [];
        }

        int version = int.Parse(match.Groups[1].ValueSpan, CultureInfo.InvariantCulture);
        return
        [
            "NET",
            $"NET{version}_0",
            .. Enumerable.Range(FirstVersion, version - FirstVersion + 1).Select(item => $"NET{item}_0_OR_GREATER"),
            .. match.Groups[2].Success ? ["WINDOWS"] : ImmutableArray<string>.Empty,
        ];
    }
}
