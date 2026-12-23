using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Evidence;

/// <summary>
/// Lists and deletes attempts. A folder only counts when its manifest names the same run, case and attempt as the path, so no other folder
/// can be deleted.
/// </summary>
public sealed class EvidenceCleaner(IEvidenceReader reader)
{
    /// <summary>Finds the attempts in <c>root/run/case/attempt-NN</c>, newest first.</summary>
    public ImmutableArray<EvidenceItem> List(string root) => !Directory.Exists(root) ? [] :
    [
        .. FoldersOf(root).SelectMany(run => FoldersOf(run)).SelectMany(owner => FoldersOf(owner)).Select(folder => ItemOf(root, folder)).OfType<EvidenceItem>()
            .OrderByDescending(item => item.DateUtc),
    ];

    /// <summary>Deletes the files that the manifest lists, the manifest and the folders that are empty then. Other files stay.</summary>
    public DeleteEvidenceResult Delete(string root, IReadOnlyList<string> folders)
    {
        int deleted = folders.Distinct(StringComparer.OrdinalIgnoreCase).Count(folder => DeleteOne(root, folder));
        return new DeleteEvidenceResult(deleted, folders.Count - deleted);
    }

    /// <summary>A link could lead to another place, so it is not followed.</summary>
    private static string[] FoldersOf(string folder)
    {
        try
        {
            return [.. Directory.EnumerateDirectories(folder).Where(item => !EvidenceFolderReader.IsLink(item))];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private EvidenceItem? ItemOf(string root, string folder)
    {
        if (reader.Read(folder, null).Attempt is not { } attempt
            || !Path.GetFullPath(folder).Equals(Path.GetFullPath(Path.Combine(root, attempt.RunId, attempt.CaseId, $"attempt-{attempt.Attempt:00}")), StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        FileInfo[] files = [.. FilesOf(attempt).Select(path => new FileInfo(path)).Where(file => file.Exists)];
        return new EvidenceItem(
            folder, attempt.RunId, attempt.CaseId, attempt.Attempt, attempt.Outcome, files.Max(file => file.LastWriteTimeUtc), files.Sum(file => file.Length));
    }

    /// <summary>The manifest goes last, so an interrupted deletion can be repeated.</summary>
    private static IEnumerable<string> FilesOf(EvidenceAttempt attempt)
    {
        IEnumerable<string> damaged = attempt.Problems.Where(problem => problem.Kind == EvidenceFaultKind.Damaged).Select(problem => Path.Combine(attempt.Folder, problem.File));
        return attempt.Pictures.Select(picture => picture.Path).Concat(damaged).Append(Path.Combine(attempt.Folder, EvidenceFolderReader.StepsName))
            .Concat(attempt.VideoPath is { } video ? [video] : []).Append(Path.Combine(attempt.Folder, EvidenceFolderReader.ManifestName)).Distinct();
    }

    private bool DeleteOne(string root, string folder)
    {
        if (!Path.IsPathFullyQualified(folder) || ItemOf(root, folder) is null || reader.Read(folder, null).Attempt is not { } attempt)
        {
            return false;
        }

        try
        {
            foreach (string path in FilesOf(attempt))
            {
                File.Delete(path);
            }

            // The attempt, the case and the run. The root always stays.
            for (string parent = folder; !Path.GetFullPath(parent).Equals(Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase); parent = Path.GetDirectoryName(parent)!)
            {
                if (Directory.EnumerateFileSystemEntries(parent).Any())
                {
                    break;
                }

                Directory.Delete(parent);
            }

            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
