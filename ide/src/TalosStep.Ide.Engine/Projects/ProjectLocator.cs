using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;

namespace TalosStep.Ide.Engine.Projects;

/// <summary>What a change on disk means for the analysis.</summary>
public enum DiskChange
{
    /// <summary>Nothing.</summary>
    None,

    /// <summary>One file must be read again.</summary>
    File,

    /// <summary>The list of files can be different.</summary>
    Folder,
}

/// <summary>
/// Finds the project of a file. It reads the names of the references as text and evaluates nothing, so it is safe for any solution.
/// </summary>
public static class ProjectLocator
{
    private const string PackagePrefix = "TalosStep";

    private static readonly string[] _extensions = [".feature", ".cs", ".csproj", ".props", ".targets"];

    private static readonly XmlReaderSettings _settings = new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };

    /// <summary>Returns the nearest project above the file when it uses TalosStep, or null.</summary>
    public static string? Find(string file)
    {
        for (string? folder = Path.GetDirectoryName(file); folder is not null; folder = Path.GetDirectoryName(folder))
        {
            string[] projects = Directory.Exists(folder)
                ? [.. Directory.EnumerateFiles(folder, "*.csproj").Order(StringComparer.Ordinal)]
                : [];
            if (projects.Length > 0)
            {
                return projects.FirstOrDefault(UsesTalosStep);
            }
        }

        return null;
    }

    /// <summary>Says what the analysis must read again after something changed on disk.</summary>
    /// <param name="projectFile">Absolute path of the project.</param>
    /// <param name="path">What changed.</param>
    /// <param name="isListChange">True when something was created or deleted, and false when only its content changed.</param>
    public static DiskChange Classify(string projectFile, string path, bool isListChange)
    {
        string name = Path.GetRelativePath(Path.GetDirectoryName(projectFile)!, path);
        if (!ProjectPaths.IsInsideProject(projectFile, path) || name.Split(Path.DirectorySeparatorChar).Any(part => part.StartsWith('.')))
        {
            return DiskChange.None;
        }

        // A deleted folder cannot be told from a file without extension.
        return _extensions.Any(extension => ProjectPaths.HasExtension(path, extension)) ? DiskChange.File
            : isListChange && (Directory.Exists(path) || !Path.HasExtension(path)) ? DiskChange.Folder
            : DiskChange.None;
    }

    /// <summary>
    /// True when the project, a <c>Directory.Build</c> file above it, or a project that it references names a TalosStep package or
    /// project.
    /// </summary>
    internal static bool UsesTalosStep(string projectFile)
    {
        HashSet<string> visited = new(ProjectPaths.Comparer) { projectFile };
        Queue<string> pending = new(visited);
        while (pending.TryDequeue(out string? current))
        {
            foreach (string file in SharedFiles(current).Prepend(current))
            {
                foreach (string reference in References(file))
                {
                    string name = reference[(reference.LastIndexOfAny(['/', '\\']) + 1)..];
                    if (name.StartsWith(PackagePrefix, StringComparison.OrdinalIgnoreCase)
                        && (name.Length == PackagePrefix.Length || name[PackagePrefix.Length] == '.'))
                    {
                        return true;
                    }

                    string path = Path.GetFullPath(
                        reference.Replace('\\', Path.DirectorySeparatorChar), Path.GetDirectoryName(file)!);
                    if (ProjectPaths.HasExtension(path, ".csproj") && visited.Add(path))
                    {
                        pending.Enqueue(path);
                    }
                }
            }
        }

        return false;
    }

    private static IEnumerable<string> SharedFiles(string projectFile)
    {
        for (string? folder = Path.GetDirectoryName(projectFile); folder is not null; folder = Path.GetDirectoryName(folder))
        {
            yield return Path.Combine(folder, "Directory.Build.props");
            yield return Path.Combine(folder, "Directory.Build.targets");
        }
    }

    /// <summary>
    /// True when the project, or else the nearest <c>Directory.Build</c> file above it, turns on the usings of the .NET SDK. Conditions are
    /// not evaluated.
    /// </summary>
    internal static bool HasImplicitUsings(string projectFile) => SharedFiles(projectFile).Prepend(projectFile)
        .Select(file => Read(file, reader => reader.LocalName == "ImplicitUsings" ? reader.ReadString().Trim() : null).LastOrDefault())
        .FirstOrDefault(value => value is not null)?.ToUpperInvariant() is "ENABLE" or "TRUE";

    private static List<string> References(string file) => Read(
        file, reader => reader.LocalName is "PackageReference" or "ProjectReference" or "Reference" ? reader.GetAttribute("Include") : null);

    /// <summary>Collects what the function returns for each element, without null and empty values.</summary>
    private static List<string> Read(string file, Func<XmlReader, string?> select)
    {
        List<string> result = [];
        try
        {
            if (File.Exists(file))
            {
                using XmlReader reader = XmlReader.Create(file, _settings);
                while (reader.Read())
                {
                    if (reader.NodeType == XmlNodeType.Element && select(reader) is { Length: > 0 } value)
                    {
                        result.Add(value);
                    }
                }
            }
        }
        catch (Exception exception) when (exception is XmlException or IOException or UnauthorizedAccessException)
        {
            // The user may be editing the file. What was read before the mistake still counts.
        }

        return result;
    }
}
