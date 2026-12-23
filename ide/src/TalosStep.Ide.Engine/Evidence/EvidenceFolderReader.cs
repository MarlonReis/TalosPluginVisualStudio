using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text.Json;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Evidence;

/// <summary>
/// Reads the files of the framework as data that somebody else can have changed. A name in the manifest is only accepted when it is a plain
/// name, and the file is only accepted when it is a normal file with the right first bytes and a possible size.
/// </summary>
public sealed class EvidenceFolderReader : IEvidenceReader
{
    internal const string ManifestName = "manifest.json";
    internal const string StepsName = "steps.jsonl";
    private const string VideoName = "recording.mp4";
    private const long LargestText = 16 * 1024 * 1024;
    private const long LargestPicture = 64 * 1024 * 1024;
    private const long LargestVideo = 2L * 1024 * 1024 * 1024;
    private const int MostSteps = 3000;
    private const int MostPictures = 500;
    private const int HeaderLength = 24;
    private const int LargestSide = 16_384;
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);
    private static readonly HashSet<string> _outcomes = new(StringComparer.Ordinal) { "Passed", "Failed", "TimedOut", "Cancelled" };
    private static readonly HashSet<string> _videoStates = new(StringComparer.Ordinal) { "Disabled", "Retained", "Discarded", "Unavailable" };
    private static readonly byte[] _png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <inheritdoc/>
    public EvidenceResult Read(string folder, string? caseId)
    {
        try
        {
            if (!Path.IsPathFullyQualified(folder) || !Directory.Exists(folder) || !Directory.EnumerateFileSystemEntries(folder).Any())
            {
                return Without(EvidenceStatus.Missing);
            }

            string path = Path.Combine(folder, ManifestName);
            if (!File.Exists(path))
            {
                return Without(EvidenceStatus.Interrupted);
            }

            if (IsLink(path) || JsonSerializer.Deserialize<Manifest>(ReadText(path), _json) is not { Attempt: { RunId: { } run, CaseId: { } owner }, Status: { } outcome } manifest)
            {
                return Without(EvidenceStatus.Corrupt);
            }

            return caseId is not null && !owner.Equals(caseId, StringComparison.OrdinalIgnoreCase) ? Without(EvidenceStatus.OtherCase)
                : !_outcomes.Contains(outcome) || (manifest.Video?.State is { } state && !_videoStates.Contains(state)) ? Without(EvidenceStatus.Newer)
                : new EvidenceResult(EvidenceStatus.Valid, Build(folder, manifest, run, owner, outcome));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return Without(EvidenceStatus.Corrupt);
        }
    }

    internal static bool IsLink(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    /// <summary>A plain name in the same folder. The rules of Windows count on every system.</summary>
    internal static bool IsPlainName(string? name) => !string.IsNullOrWhiteSpace(name)
        && name.IndexOfAny(['/', '\\', ':', '*', '?', '"', '<', '>', '|', '\0']) < 0 && name.Trim(' ', '.').Length == name.Length;

    private static EvidenceResult Without(EvidenceStatus status) => new(status, null);

    private static EvidenceAttempt Build(string folder, Manifest manifest, string run, string owner, string outcome)
    {
        List<EvidenceFault> problems = [];
        List<(string Name, string Path, int Width, int Height)> pictures = [];
        ImmutableArray<EvidenceStep> steps = [];
        string? video = null;
        foreach (string? name in (manifest.Files ?? []).Distinct().Take(MostPictures))
        {
            if (!IsPlainName(name))
            {
                problems.Add(new EvidenceFault(name ?? string.Empty, EvidenceFaultKind.Refused));
                continue;
            }

            string path = Path.Combine(folder, name!);
            if (!File.Exists(path))
            {
                problems.Add(new EvidenceFault(name!, EvidenceFaultKind.Missing));
                continue;
            }

            if (IsLink(path))
            {
                problems.Add(new EvidenceFault(name!, EvidenceFaultKind.Refused));
                continue;
            }

            bool isUsable;
            if (name == StepsName)
            {
                (steps, isUsable) = ReadSteps(path);
            }
            else if (name == VideoName)
            {
                isUsable = IsVideo(path);
                video = isUsable ? path : null;
            }
            else
            {
                (int Width, int Height)? size = name!.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? SizeOf(path) : null;
                isUsable = size is not null;
                if (size is { } found)
                {
                    pictures.Add((name, path, found.Width, found.Height));
                }
            }

            if (!isUsable)
            {
                problems.Add(new EvidenceFault(name!, EvidenceFaultKind.Damaged));
            }
        }

        int failed = steps.TakeWhile(step => step.State == "Passed").Count();
        return new EvidenceAttempt
        {
            Folder = folder,
            RunId = run,
            CaseId = owner,
            Attempt = manifest.Attempt!.Number,
            Outcome = outcome,
            Failure = manifest.Failure,
            Version = manifest.Version,
            Steps = steps,
            Pictures = PicturesOf(pictures, steps, failed),
            VideoPath = video,
            VideoState = manifest.Video?.State,
            DroppedFrames = manifest.DroppedFrames,
            Warnings = [.. (manifest.Warnings ?? []).OfType<string>()],
            Problems = problems,
            FailedStep = failed < steps.Length ? failed : null,
        };
    }

    /// <summary>
    /// The line of a named picture hides its name, so the pictures and their steps are only connected when there is one for each other.
    /// </summary>
    private static EvidencePicture[] PicturesOf(
        List<(string Name, string Path, int Width, int Height)> files, ImmutableArray<EvidenceStep> steps, int failed)
    {
        int[] shots = [.. steps.Where(step => step is { Operation: "Screenshot", State: "Passed" }).Select(step => step.Order)];
        int[] named = [.. files.Select((file, index) => (file.Name, index)).Where(file => file.Name.StartsWith("shot-", StringComparison.Ordinal)).Select(file => file.index)];
        return
        [
            .. files.Select((file, index) => new EvidencePicture(
                file.Name,
                file.Path,
                file.Name == "failure.png" ? (failed < steps.Length ? steps[failed].Order : steps.LastOrDefault()?.Order)
                    : shots.Length == named.Length && Array.IndexOf(named, index) is >= 0 and int place ? shots[place]
                    : null,
                file.Width,
                file.Height)),
        ];
    }

    private static (ImmutableArray<EvidenceStep> Steps, bool IsComplete) ReadSteps(string path)
    {
        ImmutableArray<EvidenceStep>.Builder steps = ImmutableArray.CreateBuilder<EvidenceStep>();
        try
        {
            foreach (string line in ReadText(path).Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                if (steps.Count == MostSteps || JsonSerializer.Deserialize<Step>(line, _json) is not { } step)
                {
                    return (steps.ToImmutable(), false);
                }

                steps.Add(new EvidenceStep
                {
                    Order = step.Order,
                    Utc = step.Utc.UtcDateTime,
                    Operation = step.Operation ?? string.Empty,
                    Selector = step.Selector ?? string.Empty,
                    Source = step.Origin?.Source,
                    Line = step.Origin?.Line,
                    DurationMs = step.DurationMs,
                    State = step.State ?? string.Empty,
                    OffsetMs = step.VideoOffsetMs is >= 0 ? step.VideoOffsetMs : null,
                });
            }

            return (steps.ToImmutable(), true);
        }
        catch (Exception exception) when (exception is IOException or JsonException)
        {
            // An interrupted write breaks only the end. The lines before it are good.
            return (steps.ToImmutable(), false);
        }
    }

    private static (int Width, int Height)? SizeOf(string path)
    {
        byte[] header = HeaderOf(path, LargestPicture);
        if (header.Length < HeaderLength || !header.AsSpan(0, _png.Length).SequenceEqual(_png))
        {
            return null;
        }

        int width = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(16));
        int height = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(20));
        return width is > 0 and <= LargestSide && height is > 0 and <= LargestSide ? (width, height) : null;
    }

    private static bool IsVideo(string path) =>
        HeaderOf(path, LargestVideo) is { Length: HeaderLength } header && header.AsSpan(4, 4).SequenceEqual("ftyp"u8);

    /// <summary>The first bytes, or nothing when the file is too large.</summary>
    private static byte[] HeaderOf(string path, long largest)
    {
        using FileStream file = Open(path);
        byte[] header = new byte[HeaderLength];
        return file.Length > largest ? [] : header[..file.ReadAtLeast(header, HeaderLength, throwOnEndOfStream: false)];
    }

    private static string ReadText(string path)
    {
        using FileStream file = Open(path);
        if (file.Length > LargestText)
        {
            throw new IOException("The evidence file is too large.");
        }

        using StreamReader reader = new(file);
        return reader.ReadToEnd();
    }

    /// <summary>Another program can still write, rename or delete the file.</summary>
    private static FileStream Open(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    private sealed record Manifest(
        Owner? Attempt, string? Status, string? Version, string?[]? Files, Video? Video, int DroppedFrames, string?[]? Warnings, string? Failure);

    private sealed record Owner(string? RunId, string? CaseId, int Number);

    private sealed record Video(string? State);

    private sealed record Step(
        int Order, DateTimeOffset Utc, string? Operation, string? Selector, Origin? Origin, double DurationMs, string? State, double? VideoOffsetMs);

    private sealed record Origin(string? Source, int? Line);
}
