using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace TalosStep.Ide.Protocol;

/// <summary>Where the data of a case comes from while it runs.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LiveView>))]
public enum LiveView
{
    /// <summary>The case did not send anything yet.</summary>
    Waiting,
    Live,

    /// <summary>The test program stopped sending before the end of the case. The test itself goes on.</summary>
    Lost,

    /// <summary>The case ended and never sent anything.</summary>
    Unavailable,
}

/// <summary>What happened to a step or to one of its commands.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LiveState>))]
public enum LiveState
{
    NotRun,
    Running,
    Passed,
    Failed,

    /// <summary>It started and its end is not known.</summary>
    Unknown,
}

/// <summary>The four parts of the lifecycle, in their order.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LifecyclePhase>))]
public enum LifecyclePhase
{
    Before,
    Application,
    After,
    Cleanup,
}

/// <summary>One command of a step.</summary>
public sealed record LiveCommand
{
    public required int Order { get; init; }

    /// <summary>The name in the framework, such as <c>Click</c>.</summary>
    public required string Operation { get; init; }

    /// <summary>The selector, or <c>[redacted]</c>.</summary>
    public required string Selector { get; init; }

    /// <summary>True when it only reads and repeats until it passes. False when it runs once.</summary>
    public bool IsCheck { get; init; }

    public LiveState State { get; init; }

    /// <summary>The type name of the exception of a failure.</summary>
    public string? Failure { get; init; }

    public DateTime StartedUtc { get; init; }

    public double DurationMs { get; init; }

    public double? LimitMs { get; init; }
}

/// <summary>One step of the feature with the commands that it sent.</summary>
public sealed record LiveStep
{
    /// <summary>Empty for commands that belong to no step of the feature.</summary>
    public required string Keyword { get; init; }

    public required string Text { get; init; }

    public SourcePosition? Position { get; init; }

    public SourcePosition? Definition { get; init; }

    public LiveState State { get; init; }

    /// <summary>The time of all its commands.</summary>
    public double DurationMs { get; init; }

    public IReadOnlyList<LiveCommand> Commands { get; init; } = [];
}

/// <summary>One command, dependency or application of the lifecycle.</summary>
public sealed record LiveProcess
{
    public required LifecyclePhase Phase { get; init; }

    public required int Order { get; init; }

    /// <summary>The file name without its folder, or null for a wait.</summary>
    public string? FileName { get; init; }

    /// <summary>The word of the framework, such as <c>Ready</c>, or the type name of an exception.</summary>
    public required string State { get; init; }

    public int? ProcessId { get; init; }

    public double DurationMs { get; init; }

    public int? ExitCode { get; init; }

    /// <summary>The fixed code of a known failure, such as <c>CommandTimeout</c>.</summary>
    public string? Cause { get; init; }

    public bool IsFailure { get; init; }

    /// <summary>True when nothing failed before it. The other failures are secondary.</summary>
    public bool IsFirstFailure { get; init; }
}

/// <summary>One case of a run, step by step.</summary>
public sealed record LiveCase
{
    public required string RunId { get; init; }

    public required string CaseId { get; init; }

    public required string Title { get; init; }

    public LiveView View { get; init; }

    public bool IsFinished { get; init; }

    /// <summary>The result of the test, once it is known.</summary>
    public CaseOutcome? Outcome { get; init; }

    /// <summary>The fixed code of the failure that ended the attempt, or null.</summary>
    public string? Cause { get; init; }

    /// <summary>True when the steps come from the evidence files, because the live view was not complete.</summary>
    public bool IsFromEvidence { get; init; }

    public string? EvidenceFolder { get; init; }

    public IReadOnlyList<LiveStep> Steps { get; init; } = [];

    public IReadOnlyList<LiveProcess> Processes { get; init; } = [];
}
