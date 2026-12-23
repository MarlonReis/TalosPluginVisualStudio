using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace TalosStep.Ide.Protocol;

/// <summary>Asks to run cases of one project.</summary>
public sealed record RunRequest
{
    /// <summary>The project, or null to use the one of <see cref="FeaturePath"/>.</summary>
    public string? ProjectFile { get; init; }

    /// <summary>Limits the run to one feature.</summary>
    public string? FeaturePath { get; init; }

    /// <summary>Limits the run to the scenario or the example at a line of the feature. The first line is 1.</summary>
    public int? Line { get; init; }

    /// <summary>The cases to run. Empty runs every case of the feature or of the project.</summary>
    public IReadOnlyList<string> CaseIds { get; init; } = [];

    /// <summary>True to wait for a debugger before the first test.</summary>
    public bool IsDebug { get; init; }

    /// <summary>True to keep the recording when a case passes, for a later comparison.</summary>
    public bool KeepsVideo { get; init; }
}

/// <summary>Names one run.</summary>
public sealed class RunReference
{
    public required string RunId { get; init; }
}

/// <summary>What a run is doing.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RunState>))]
public enum RunState
{
    /// <summary>Another run is using the desktop.</summary>
    Queued,
    Building,
    Running,

    /// <summary>The test process waits for <see cref="RunInfo.Debugger"/>.</summary>
    WaitingForDebugger,

    /// <summary>The user stopped it and the cleanup of the application is running.</summary>
    Stopping,
    Finished,
}

/// <summary>How a run ended.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RunOutcome>))]
public enum RunOutcome
{
    /// <summary>It did not end yet.</summary>
    None,

    /// <summary>Every case passed.</summary>
    Passed,

    /// <summary>At least one case failed.</summary>
    Failed,

    /// <summary>No case failed, but at least one was skipped.</summary>
    Skipped,
    BuildFailed,

    /// <summary>The test program found no test for a case.</summary>
    NoTests,
    Cancelled,

    /// <summary>The result of a case is missing or cannot be read.</summary>
    Incomplete,

    /// <summary>The test program does not have the options that the extension needs.</summary>
    Unsupported,
}

/// <summary>The process that a debugger must attach to.</summary>
/// <param name="ProcessId">The ID that the test program wrote.</param>
/// <param name="StartedUtc">When it started. An ID alone can belong to another process later.</param>
/// <param name="Name">The name of the process without extension.</param>
public sealed record DebugTarget(int ProcessId, DateTime StartedUtc, string Name);

/// <summary>The result of one case in one run.</summary>
public sealed record CaseRun(string CaseId, CaseOutcome Outcome, double DurationMs)
{
    /// <summary>The folder with the evidence, or null when there is none.</summary>
    public string? EvidenceFolder { get; init; }
}

/// <summary>The state of one run.</summary>
public sealed record RunInfo
{
    public required string Id { get; init; }

    public required string ProjectFile { get; init; }

    public required IReadOnlyList<string> CaseIds { get; init; }

    public bool IsDebug { get; init; }

    public RunState State { get; init; }

    public RunOutcome Outcome { get; init; }

    public DateTime StartedUtc { get; init; }

    public double DurationMs { get; init; }

    public IReadOnlyList<CaseRun> Cases { get; init; } = [];

    /// <summary>Set while the state is <see cref="RunState.WaitingForDebugger"/>.</summary>
    public DebugTarget? Debugger { get; init; }

    /// <summary>Calls in C# that set a time limit. They win over the longer limits of a debug run.</summary>
    public IReadOnlyList<SourcePosition> FixedLimits { get; init; } = [];

    /// <summary>The calls in C# that win when the user asked to keep the recordings.</summary>
    public IReadOnlyList<SourcePosition> FixedVideo { get; init; } = [];

    /// <summary>Processes of this run that may still be open, as name and ID.</summary>
    public IReadOnlyList<string> LeftProcesses { get; init; } = [];
}

/// <summary>Asks for what changed. The answer waits until something does.</summary>
public sealed class RunChangesRequest
{
    /// <summary>The number of the last answer, or 0.</summary>
    public required long After { get; init; }
}

/// <summary>What changed since the last answer.</summary>
public sealed class RunChangesResult
{
    /// <summary>The number to send in the next request.</summary>
    public required long Number { get; init; }

    /// <summary>The new state of each run that changed, oldest first.</summary>
    public required IReadOnlyList<RunInfo> Runs { get; init; }

    /// <summary>
    /// Every run that did not finish. A run that the client knows and that is not here belongs to a helper process that ended.
    /// </summary>
    public required IReadOnlyList<string> OpenRuns { get; init; }

    /// <summary>The cases whose steps changed.</summary>
    public IReadOnlyList<LiveCase> Live { get; init; } = [];

    /// <summary>New lines of the build and of the test program. They are for the user and never for a log.</summary>
    public required IReadOnlyList<string> Output { get; init; }
}

/// <summary>One case with its last result.</summary>
public sealed record CaseItem(CaseInfo Case, CaseResult? Result);

/// <summary>One feature with its cases.</summary>
public sealed class CaseFeature
{
    public required string Path { get; init; }

    public string? Name { get; init; }

    public required bool IsValid { get; init; }

    public required IReadOnlyList<CaseItem> Cases { get; init; }
}

/// <summary>Every case of one project.</summary>
public sealed class CaseListResult
{
    public required bool IsPartial { get; init; }

    public required IReadOnlyList<CaseFeature> Features { get; init; }
}
