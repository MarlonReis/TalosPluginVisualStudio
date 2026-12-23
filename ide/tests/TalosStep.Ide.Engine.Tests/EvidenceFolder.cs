using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TalosStep.Core;
using TalosStep.Lifecycle;

namespace TalosStep.Ide.Engine.Tests;

/// <summary>Writes evidence with the real report of the framework, so a change of its format breaks these tests.</summary>
internal static class EvidenceFolder
{
    public static string Write(
        string root, string run, string caseId, Outcome outcome, IEnumerable<StepRecord> steps, string[]? files = null, VideoState video = VideoState.Disabled, int attempt = 1)
    {
        string folder = Path.Combine(root, run, caseId, $"attempt-{attempt:00}");
        Directory.CreateDirectory(folder);
        EvidenceReport report = new();
        foreach (StepRecord step in steps)
        {
            report.Add(step);
        }

        File.WriteAllBytes(Path.Combine(folder, "steps.jsonl"), report.StepsJsonl());
        foreach (string file in files ?? [])
        {
            File.WriteAllBytes(Path.Combine(folder, file), file.EndsWith(".mp4", StringComparison.Ordinal) ? Video : Png(800, 600));
        }

        File.WriteAllBytes(
            Path.Combine(folder, "manifest.json"),
            report.Manifest(
                new AttemptId(run, caseId, attempt), outcome, "2.1", Array.Empty<LifecycleEvent>(), [.. files ?? [], "steps.jsonl"], video, 3, ["One warning."],
                outcome == Outcome.Passed ? null : "TimeoutException"));
        return folder;
    }

    public static StepRecord Step(int order, int line, Operation operation = Operation.Click, string state = "Passed", double? offset = null, string selector = "#Save", double duration = 20) =>
        new(order, DateTimeOffset.UnixEpoch, operation, selector, new StepOrigin("Given", operation.ToString(), "A.feature", line), duration, state, offset);

    /// <summary>The start of a picture is enough to know its size.</summary>
    public static byte[] Png(int width, int height)
    {
        byte[] bytes = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, .. new byte[24]];
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(16), width);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(20), height);
        return bytes;
    }

    public static byte[] Video => [0, 0, 0, 24, .. "ftyp"u8, .. new byte[40]];

    /// <summary>The content and the time of every file, to prove that nothing changed.</summary>
    public static string Snapshot(string folder) => string.Join('\n', Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Order()
        .Select(path => $"{path} {File.GetLastWriteTimeUtc(path).Ticks} {Convert.ToHexString(File.ReadAllBytes(path))}"));
}
