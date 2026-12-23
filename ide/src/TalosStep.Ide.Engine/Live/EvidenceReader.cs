using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace TalosStep.Ide.Engine.Live;

/// <summary>
/// Reads <c>manifest.json</c> and <c>steps.jsonl</c> of one attempt as if the channel had sent them. It completes a live view that was lost.
/// </summary>
public static class EvidenceReader
{
    private const long LargestFile = 16 * 1024 * 1024;

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    /// <summary>Returns the events in their order, or null when the files are missing, broken or of another attempt.</summary>
    /// <param name="folder">The folder with both files.</param>
    /// <param name="caseId">The case that must own them.</param>
    /// <param name="attempt">The attempt that the live view showed, or null when it showed none.</param>
    public static ImmutableArray<LiveEvent>? Read(string folder, string caseId, LiveAttempt? attempt)
    {
        try
        {
            string path = Path.Combine(folder, "manifest.json");
            Manifest? manifest = JsonSerializer.Deserialize<Manifest>(ReadText(path), _json);
            if (manifest is not { Attempt: { CaseId: not null } owner }
                || !owner.CaseId.Equals(caseId, StringComparison.OrdinalIgnoreCase)
                || (attempt is not null && attempt != owner))
            {
                return null;
            }

            // The lifecycle starts the application before the first step and ends it after the last one.
            Phase[] phases = manifest.Phases ?? [];
            int before = phases.TakeWhile(phase => phase is { Name: "Before" } or { Name: "Application", State: "Started" }).Count();
            List<LiveEvent> events = [Event(LiveEventKind.AttemptStarted)];
            events.AddRange(phases.Take(before).Select(FromPhase));
            events.AddRange(ReadText(Path.Combine(folder, "steps.jsonl")).Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(line => FromStep(JsonSerializer.Deserialize<Step>(line, _json)!)));
            events.AddRange(phases.Skip(before).Select(FromPhase));
            events.Add(Event(LiveEventKind.AttemptFinished) with { State = manifest.Status, Manifest = path });
            return [.. events.Select((item, index) => item with { Sequence = index + 1 })];

            LiveEvent Event(LiveEventKind kind) => new() { Attempt = owner, Sequence = 0, Type = kind };

            LiveEvent FromPhase(Phase phase) => Event(LiveEventKind.Lifecycle) with
            {
                Phase = phase.Name,
                Order = phase.Order,
                State = phase.State,
                DurationMs = phase.Duration.TotalMilliseconds,
                ProcessId = phase.ProcessId,
                ExitCode = phase.ExitCode,
                FileName = phase.FileName,
                Cause = phase.Cause,
            };

            LiveEvent FromStep(Step step) => Event(LiveEventKind.StepFinished) with
            {
                Utc = step.Utc,
                Order = step.Order,
                Operation = step.Operation,
                Selector = step.Selector,
                Source = step.Origin?.Source,
                Line = step.Origin?.Line,
                DurationMs = step.DurationMs,
                State = step.State,
            };
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static string ReadText(string path) => new FileInfo(path).Length <= LargestFile
        ? File.ReadAllText(path)
        : throw new IOException("The evidence file is too large.");

    private sealed record Manifest(LiveAttempt? Attempt, string? Status, Phase[]? Phases);

    private sealed record Phase(
        [property: System.Text.Json.Serialization.JsonPropertyName("phase")] string? Name,
        int Order,
        string? State,
        TimeSpan Duration,
        int? ProcessId,
        int? ExitCode,
        string? FileName,
        string? Cause);

    private sealed record Step(int Order, DateTimeOffset Utc, string? Operation, string? Selector, Origin? Origin, double DurationMs, string? State);

    private sealed record Origin(string? Source, int? Line);
}
