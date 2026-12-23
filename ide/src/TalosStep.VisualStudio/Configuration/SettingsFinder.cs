using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace TalosStep.VisualStudio.Configuration;

/// <summary>Finds the settings files of the projects.</summary>
internal static class SettingsFinder
{
    public const string FileName = "talosstep.json";

    public static IReadOnlyList<string> Find(IEnumerable<string> projectFiles, Func<string, bool> exists) =>
    [
        .. projectFiles.Select(project => Path.Combine(Path.GetDirectoryName(project)!, FileName))
            .Where(exists).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase),
    ];
}
