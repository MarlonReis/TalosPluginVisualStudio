using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using TalosStep.Ide.Engine.Features;
using TalosStep.Ide.Engine.Projects;
using TalosStep.Ide.Engine.Workspace;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Results;

/// <summary>One result in the history.</summary>
/// <param name="ProjectFile">The project of the case.</param>
/// <param name="CaseId">The case.</param>
/// <param name="Outcome">How it ended.</param>
/// <param name="DateUtc">When its tests started, after the build.</param>
/// <param name="DurationMs">How long it ran.</param>
/// <param name="EvidenceFolder">The evidence, or null.</param>
public sealed record HistoryEntry(
    string ProjectFile, string CaseId, CaseOutcome Outcome, DateTime DateUtc, double DurationMs, string? EvidenceFolder)
{
    /// <summary>The commit of the code, or null.</summary>
    public string? Revision { get; init; }

    /// <summary>Tells if the feature is still the one that ran, or null.</summary>
    public string? FeatureHash { get; init; }
}

/// <summary>
/// Keeps the results of this user in <c>.vs/TalosStep/results.json</c>, which version control ignores. A file that cannot be read or
/// written only loses the history.
/// </summary>
/// <param name="folder">The <c>.vs/TalosStep</c> folder.</param>
/// <param name="entriesForCase">How many results of one case stay.</param>
/// <param name="longestFile">The largest file, in characters. The oldest results leave first.</param>
public sealed class RunHistory(string folder, int entriesForCase = 10, int longestFile = 4_000_000) : ICaseResults
{
    private const string FileName = "results.json";

    private readonly Lock gate = new();
    private List<HistoryEntry>? entries;

    /// <summary>Adds the results of one run.</summary>
    public void Add(IEnumerable<HistoryEntry> results)
    {
        lock (gate)
        {
            List<HistoryEntry> all = [.. Load(), .. results];
            all =
            [
                .. all.GroupBy(entry => (entry.ProjectFile.ToUpperInvariant(), entry.CaseId.ToUpperInvariant()))
                    .SelectMany(group => group.OrderBy(entry => entry.DateUtc).TakeLast(entriesForCase))
                    .OrderBy(entry => entry.DateUtc),
            ];
            string text = JsonSerializer.Serialize(all);
            while (text.Length > longestFile)
            {
                all.RemoveRange(0, (all.Count + 1) / 2);
                text = JsonSerializer.Serialize(all);
            }

            entries = all;
            Save(text);
        }
    }

    /// <summary>The results of one case, newest first.</summary>
    public IReadOnlyList<HistoryEntry> List(string projectFile, string caseId)
    {
        lock (gate)
        {
            return [.. Load().Where(entry => IsOf(entry, projectFile) && Same(entry.CaseId, caseId)).OrderByDescending(entry => entry.DateUtc)];
        }
    }

    /// <inheritdoc/>
    public Func<FeatureDocument, string, CaseResult?> Open(ProjectSnapshot project)
    {
        Dictionary<string, HistoryEntry> last;
        lock (gate)
        {
            last = Load().Where(entry => IsOf(entry, project.ProjectFile))
                .GroupBy(entry => entry.CaseId, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.MaxBy(entry => entry.DateUtc)!, StringComparer.OrdinalIgnoreCase);
        }

        Lazy<DateTime> change = new(() => LastChange(project));
        return (document, caseId) => last.TryGetValue(caseId, out HistoryEntry? entry)
            ? new CaseResult(entry.Outcome, entry.DurationMs)
            {
                DateUtc = entry.DateUtc,
                EvidenceFolder = entry.EvidenceFolder,
                IsOutdated = change.Value > entry.DateUtc || File.GetLastWriteTimeUtc(document.Path) > entry.DateUtc,
            }
            : null;
    }

    private static bool Same(string first, string second) => first.Equals(second, StringComparison.OrdinalIgnoreCase);

    private static bool IsOf(HistoryEntry entry, string projectFile) => ProjectPaths.Comparer.Equals(entry.ProjectFile, projectFile);

    /// <summary>The last change of the code, of the project or of the compiled tests. A missing file counts as very old.</summary>
    private static DateTime LastChange(ProjectSnapshot project)
    {
        string output = Path.Combine(Path.GetDirectoryName(project.ProjectFile)!, "bin");
        IEnumerable<string> assemblies = Directory.Exists(output)
            ? Directory.EnumerateFiles(output, Path.GetFileNameWithoutExtension(project.ProjectFile) + ".dll", SearchOption.AllDirectories)
            : [];
        return project.Sources.Trees.Select(tree => tree.FilePath).Distinct(ProjectPaths.Comparer)
            .Append(project.ProjectFile).Concat(assemblies)
            .Max(File.GetLastWriteTimeUtc);
    }

    private List<HistoryEntry> Load()
    {
        if (entries is not null)
        {
            return entries;
        }

        try
        {
            entries = JsonSerializer.Deserialize<List<HistoryEntry>>(File.ReadAllText(Path.Combine(folder, FileName)));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            // The first run, or a damaged file. The next run writes a new one.
        }

        return entries ??= [];
    }

    private void Save(string text)
    {
        string path = Path.Combine(folder, FileName);
        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(path + ".new", text);
            File.Move(path + ".new", path, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The results of this session stay in memory.
        }
    }
}
