using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace TalosStep.Ide.Engine.Projects;

/// <summary>Finds the assemblies of the restored packages in <c>project.assets.json</c>.</summary>
internal static class PackageAssemblies
{
    /// <summary>Returns nothing when the project was not restored or the file is not usable.</summary>
    public static ImmutableArray<string> Read(string assetsFile, string framework)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(assetsFile));
            JsonElement root = document.RootElement;
            string[] folders = [.. root.GetProperty("packageFolders").EnumerateObject().Select(folder => folder.Name)];
            JsonElement libraries = root.GetProperty("libraries");
            JsonElement target = root.GetProperty("targets").EnumerateObject()
                .First(item => item.Name.StartsWith(framework, StringComparison.OrdinalIgnoreCase)).Value;
            return
            [
                .. target.EnumerateObject()
                    .Where(package => package.Value.TryGetProperty("compile", out _))
                    .SelectMany(package => Files(package, libraries, folders))
                    .Where(File.Exists),
            ];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException
            or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return [];
        }
    }

    private static IEnumerable<string> Files(JsonProperty package, JsonElement libraries, string[] folders)
    {
        // Project references have no "path" of a package folder. Their sources are read instead.
        string path = libraries.GetProperty(package.Name).GetProperty("path").GetString()!;
        return from file in package.Value.GetProperty("compile").EnumerateObject()
               where ProjectPaths.HasExtension(file.Name, ".dll")
               from folder in folders
               select Path.GetFullPath(Path.Combine(folder, path, file.Name));
    }
}
