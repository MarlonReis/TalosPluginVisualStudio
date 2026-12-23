using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace TalosStep.Ide.Protocol;

/// <summary>What a folder of evidence has.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<EvidenceStatus>))]
public enum EvidenceStatus
{
    Valid,

    /// <summary>The folder does not exist or is empty.</summary>
    Missing,

    /// <summary>There are files but no manifest, which the framework writes last. The attempt was interrupted.</summary>
    Interrupted,

    /// <summary>The manifest cannot be read.</summary>
    Corrupt,

    /// <summary>The manifest has a state that this version does not know.</summary>
    Newer,

    /// <summary>The manifest belongs to another case.</summary>
    OtherCase,
}

/// <summary>Why a listed file cannot be used.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<EvidenceFaultKind>))]
public enum EvidenceFaultKind
{
    /// <summary>The name points outside the folder, or the file is a link.</summary>
    Refused,

    Missing,

    /// <summary>The content is not what the name says, or it is too large.</summary>
    Damaged,
}

/// <summary>A listed file that is not used.</summary>
public sealed record EvidenceFault(string File, EvidenceFaultKind Kind);

/// <summary>One line of <c>steps.jsonl</c>, with its place in the feature when it is known.</summary>
public sealed record EvidenceStep
{
    public required int Order { get; init; }

    public DateTime Utc { get; init; }

    public string Operation { get; init; } = string.Empty;

    public string Selector { get; init; } = string.Empty;

    /// <summary>The name of the file of the origin, without its folder.</summary>
    public string? Source { get; init; }

    public int? Line { get; init; }

    public double DurationMs { get; init; }

    /// <summary><c>Passed</c>, or the type of the failure.</summary>
    public string State { get; init; } = string.Empty;

    /// <summary>The position in the recording, or null.</summary>
    public double? OffsetMs { get; init; }

    /// <summary>The time limit in the settings of now, for a command that waits.</summary>
    public double? LimitMs { get; init; }

    /// <summary>The keyword and the sentence of the feature, or null.</summary>
    public string? Sentence { get; init; }

    public SourcePosition? Position { get; init; }

    public SourcePosition? Definition { get; init; }

    /// <summary>What a check expected, only when it is a constant in the code.</summary>
    public string? Expected { get; init; }
}

/// <summary>One picture. The step is the one that it belongs to, or null for a picture without steps.</summary>
public sealed record EvidencePicture(string Name, string Path, int? Order, int Width, int Height);

/// <summary>One attempt of a case.</summary>
public sealed record EvidenceAttempt
{
    public required string Folder { get; init; }

    public required string RunId { get; init; }

    public required string CaseId { get; init; }

    public required int Attempt { get; init; }

    /// <summary>The outcome that the framework wrote.</summary>
    public required string Outcome { get; init; }

    /// <summary>The type of the failure, or null.</summary>
    public string? Failure { get; init; }

    /// <summary>The version of the application, or null.</summary>
    public string? Version { get; init; }

    public IReadOnlyList<EvidenceStep> Steps { get; init; } = [];

    public IReadOnlyList<EvidencePicture> Pictures { get; init; } = [];

    /// <summary>The recording, or null.</summary>
    public string? VideoPath { get; init; }

    /// <summary>What the framework says about the recording, or null.</summary>
    public string? VideoState { get; init; }

    public int DroppedFrames { get; init; }

    public IReadOnlyList<string> Warnings { get; init; } = [];

    public IReadOnlyList<EvidenceFault> Problems { get; init; } = [];

    /// <summary>The row of the examples, or null.</summary>
    public int? ExampleLine { get; init; }

    /// <summary>The position in the list of the first step that did not pass, or null.</summary>
    public int? FailedStep { get; init; }

    /// <summary>When the run started, or null when this computer did not run it.</summary>
    public DateTime? DateUtc { get; init; }

    /// <summary>The revision of the code, or null.</summary>
    public string? Revision { get; init; }

    /// <summary>True when the feature is not the one that ran, and null when nobody knows.</summary>
    public bool? HasFeatureChanged { get; init; }
}

/// <summary>
/// What to read. The folder comes from a run, or the user chose it. Without a case any one is accepted, and without a project there are no
/// sentences and no history.
/// </summary>
public sealed record EvidenceRequest(string Folder, string? CaseId, string? ProjectFile);

/// <summary>What was read. The attempt is null when the status is not <see cref="EvidenceStatus.Valid"/>.</summary>
public sealed record EvidenceResult(EvidenceStatus Status, EvidenceAttempt? Attempt);

/// <summary>What one pair of a comparison means.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PairKind>))]
public enum PairKind
{
    Same,

    /// <summary>The same step ended in another way.</summary>
    OtherState,

    /// <summary>Only the failed run has the step.</summary>
    Added,

    /// <summary>Only the passed run has the step.</summary>
    Removed,
}

/// <summary>Two positions in the lists of steps. One of them is null when only one run has the step.</summary>
public sealed record EvidencePair(PairKind Kind, int? Current, int? Passed)
{
    /// <summary>The time of the current run minus the time of the passed one.</summary>
    public double? DifferenceMs { get; init; }
}

/// <summary>A run next to the last one that passed.</summary>
public sealed record EvidenceComparison
{
    /// <summary>Null when no run of this case passed, or when its evidence cannot be read.</summary>
    public EvidenceAttempt? Passed { get; init; }

    /// <summary>What happened to the evidence of the passed run. <see cref="EvidenceStatus.Missing"/> when there is none.</summary>
    public required EvidenceStatus PassedStatus { get; init; }

    public IReadOnlyList<EvidencePair> Pairs { get; init; } = [];

    /// <summary>The first pair that is not the same, or null.</summary>
    public int? FirstDifference { get; init; }
}

/// <summary>One attempt that can be deleted.</summary>
public sealed record EvidenceItem(string Folder, string RunId, string CaseId, int Attempt, string Outcome, DateTime DateUtc, long Bytes);

/// <summary>Everything that the framework wrote for a project.</summary>
public sealed record EvidenceList(IReadOnlyList<EvidenceItem> Items);

/// <summary>The attempts that the user confirmed.</summary>
public sealed record DeleteEvidenceRequest(string ProjectFile, IReadOnlyList<string> Folders);

/// <summary>How many attempts are gone, and how many stay because they changed or are in use.</summary>
public sealed record DeleteEvidenceResult(int Deleted, int Kept);

/// <summary>One picture of a recording.</summary>
public sealed record FrameRequest(string VideoPath, double OffsetMs);

/// <summary>A PNG, or null when the recording cannot be read.</summary>
public sealed record FrameResult(byte[]? Png, double DurationMs);

/// <summary>Two pictures to compare, as PNG.</summary>
public sealed record DifferenceRequest(byte[] First, byte[] Second);

/// <summary>The first picture with the changed areas marked, or null when the pictures have different sizes or cannot be read.</summary>
public sealed record DifferenceResult(byte[]? Png, double ChangedShare);
