using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using TalosStep.Ide.Engine.Projects;

namespace TalosStep.Ide.Engine.Workspace;

/// <summary>
/// The folders whose projects MSBuild may evaluate. The user writes them, so a solution from another place never becomes trusted by itself.
/// </summary>
public static class TrustedFolders
{
    /// <summary>Separates the folders in the option.</summary>
    public const char Separator = ';';

    /// <summary>Reads the option. An entry that is not an absolute path trusts nothing.</summary>
    public static ImmutableArray<string> Parse(string text) =>
    [
        .. text.Split(Separator, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(folder => Path.IsPathFullyQualified(folder))
            .Select(folder => Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder))),
    ];

    /// <summary>True when a file is below one of the folders.</summary>
    public static bool Cover(ImmutableArray<string> folders, string file)
    {
        for (string? folder = Path.GetDirectoryName(Path.GetFullPath(file)); folder is not null; folder = Path.GetDirectoryName(folder))
        {
            if (folders.Contains(folder, ProjectPaths.Comparer))
            {
                return true;
            }
        }

        return false;
    }
}
