using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace TalosStep.VisualStudio.Activation;

/// <summary>What the extension needs to know about the open solution.</summary>
internal sealed record SolutionInfo(string? Path, IReadOnlyCollection<string> References)
{
    private const string PackagePrefix = "TalosStep";

    public static SolutionInfo None { get; } = new(null, []);

    /// <summary>Gets the solution folder when a project references TalosStep, or null otherwise.</summary>
    public string? TalosStepFolder =>
        !string.IsNullOrEmpty(Path) && References.Any(IsTalosStep) ? System.IO.Path.GetDirectoryName(Path) : null;

    /// <summary>Accepts "TalosStep" and "TalosStep.*" as a package name or as a project path.</summary>
    internal static bool IsTalosStep(string reference)
    {
        string name = reference[(reference.LastIndexOfAny(['/', '\\']) + 1)..];
        return name.StartsWith(PackagePrefix, StringComparison.OrdinalIgnoreCase)
            && (name.Length == PackagePrefix.Length || name[PackagePrefix.Length] == '.');
    }
}

internal interface ISolutionReader
{
    System.Threading.Tasks.Task<SolutionInfo> ReadAsync(System.Threading.CancellationToken cancellationToken);
}
