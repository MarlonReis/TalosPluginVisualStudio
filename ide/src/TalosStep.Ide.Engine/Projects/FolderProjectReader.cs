using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.IO.Enumeration;
using System.Linq;
using System.Threading;

namespace TalosStep.Ide.Engine.Projects;

/// <summary>Lists the files below the project folder. It reads names only, and it never runs anything.</summary>
internal static class FolderProjectReader
{
    /// <summary>The usings that the .NET SDK adds, plus the namespace that every step file needs.</summary>
    private static readonly ImmutableArray<string> _usings =
    [
        "System", "System.Collections.Generic", "System.IO", "System.Linq", "System.Net.Http", "System.Threading",
        "System.Threading.Tasks", "TalosStep.Gherkin",
    ];

    public static ProjectSources Read(string projectFile, CancellationToken cancellationToken)
    {
        List<string> sources = [];
        List<string> features = [];
        foreach (string path in Enumerate(Path.GetDirectoryName(projectFile)!))
        {
            cancellationToken.ThrowIfCancellationRequested();
            (ProjectPaths.HasExtension(path, ".cs") ? sources : features).Add(path);
        }

        ProjectTarget target = new(
            string.Empty,
            [.. sources.Order(StringComparer.Ordinal)],
            [],
            ["DEBUG", "TRACE", .. FrameworkSymbols.For("net10.0")],
            _usings)
        {
            AreUsingsCertain = ProjectLocator.HasImplicitUsings(projectFile),
        };
        return new ProjectSources(projectFile, true, [target], [.. features.Order(StringComparer.Ordinal)]);
    }

    /// <summary>Links are not followed, so a loop or a folder outside the project is never read.</summary>
    private static FileSystemEnumerable<string> Enumerate(string folder) => new(
        folder,
        (ref FileSystemEntry entry) => entry.ToFullPath(),
        new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
        })
    {
        ShouldIncludePredicate = (ref FileSystemEntry entry) => !entry.IsDirectory && IsRelevant(entry.FileName),
        ShouldRecursePredicate = (ref FileSystemEntry entry) =>
            entry.FileName[0] != '.' && !ProjectPaths.IsOutputFolder(entry.FileName),
    };

    private static bool IsRelevant(ReadOnlySpan<char> name) =>
        name.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".feature", StringComparison.OrdinalIgnoreCase);
}
