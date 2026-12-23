using System;
using System.IO;
using System.Linq;

namespace TalosStep.Ide.Engine.Projects;

internal static class ProjectPaths
{
    /// <summary>Visual Studio runs on Windows, where letter case does not make a path different.</summary>
    public static StringComparer Comparer => StringComparer.OrdinalIgnoreCase;

    public static bool HasExtension(string path, string extension) =>
        Path.GetExtension(path).Equals(extension, StringComparison.OrdinalIgnoreCase);

    public static bool IsOutputFolder(ReadOnlySpan<char> name) =>
        name.Equals("bin", StringComparison.OrdinalIgnoreCase) || name.Equals("obj", StringComparison.OrdinalIgnoreCase);

    /// <summary>True for a path below the folder of the project that is not in <c>bin</c> or <c>obj</c>.</summary>
    public static bool IsInsideProject(string projectFile, string path)
    {
        string relative = Path.GetRelativePath(Path.GetDirectoryName(projectFile)!, path);
        string[] parts = relative.Split(Path.DirectorySeparatorChar);
        return !Path.IsPathRooted(relative) && parts is not ["..", ..] && !parts.Any(part => IsOutputFolder(part));
    }

    /// <summary>True for files under <c>bin</c> or <c>obj</c> of the project. Linked files outside its folder are kept.</summary>
    public static bool IsOutput(string projectFile, string path)
    {
        string relative = Path.GetRelativePath(Path.GetDirectoryName(projectFile)!, path);
        return IsOutputFolder(relative.Split(Path.DirectorySeparatorChar)[0]);
    }
}
