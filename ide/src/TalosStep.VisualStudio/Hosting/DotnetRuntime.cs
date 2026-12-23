using System;
using System.Globalization;
using System.Linq;

namespace TalosStep.VisualStudio.Hosting;

/// <summary>Reads the output of "dotnet --list-runtimes".</summary>
internal static class DotnetRuntime
{
    public const int RequiredMajor = 10;

    public const string Base = "Microsoft.NETCore.App";
    public const string Desktop = "Microsoft.WindowsDesktop.App";

    public static bool IsInstalled(string? listing, string framework = Base) =>
        (listing ?? string.Empty)
            .Split('\n')
            .Where(line => line.StartsWith(framework + " ", StringComparison.Ordinal))
            .Select(line => line[(framework.Length + 1)..].Split('.')[0])
            .Any(major => major == RequiredMajor.ToString(CultureInfo.InvariantCulture));
}
