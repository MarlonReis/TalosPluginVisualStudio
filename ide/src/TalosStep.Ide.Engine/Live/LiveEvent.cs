using System;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TalosStep.Ide.Engine.Live;

/// <summary>The kinds of event that the framework sends.</summary>
public enum LiveEventKind
{
    AttemptStarted,
    StepStarted,
    StepFinished,
    Lifecycle,
    AttemptFinished,
}

/// <summary>The identity of an attempt.</summary>
public sealed record LiveAttempt(string RunId, string CaseId, int Number);

/// <summary>One line of the event channel of the framework. Its text comes from another process, so it is only data.</summary>
public sealed record LiveEvent
{
    /// <summary>The only version of the channel that this extension knows.</summary>
    public const int KnownVersion = 1;

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    public int Version { get; init; } = KnownVersion;

    public required LiveAttempt Attempt { get; init; }

    public required long Sequence { get; init; }

    public DateTimeOffset Utc { get; init; }

    [JsonConverter(typeof(KindConverter))]
    public required LiveEventKind Type { get; init; }

    public int Order { get; init; }

    public string? Operation { get; init; }

    public string? Selector { get; init; }

    public string? Source { get; init; }

    public int? Line { get; init; }

    public string? State { get; init; }

    public double DurationMs { get; init; }

    public double? LimitMs { get; init; }

    public string? Phase { get; init; }

    public string? FileName { get; init; }

    public int? ProcessId { get; init; }

    public int? ExitCode { get; init; }

    public string? Cause { get; init; }

    public string? Manifest { get; init; }

    /// <summary>Reads one line. A line that this version cannot understand gives null.</summary>
    public static LiveEvent? Parse(ReadOnlySpan<byte> line)
    {
        try
        {
            LiveEvent? value = JsonSerializer.Deserialize<LiveEvent>(line, _json);
            return value is { Version: KnownVersion, Sequence: > 0, Attempt: { RunId: not null, CaseId: not null } } ? value : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private sealed class KindConverter() : JsonStringEnumConverter<LiveEventKind>(JsonNamingPolicy.CamelCase, allowIntegerValues: false);
}
