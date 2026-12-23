using System.Collections.Generic;

namespace TalosStep.Ide.Protocol;

/// <summary>Names one file. The helper process finds its project.</summary>
public sealed class FileRequest
{
    /// <summary>Absolute path of a <c>.cs</c> or <c>.feature</c> file.</summary>
    public required string Path { get; init; }
}

/// <summary>The last known result of one case.</summary>
/// <param name="Outcome">How it ended.</param>
/// <param name="DurationMs">How long it took.</param>
public sealed record CaseResult(CaseOutcome Outcome, double DurationMs)
{
    /// <summary>True when the feature, the C# code or the compiled tests changed after the case ran.</summary>
    public bool IsOutdated { get; init; }

    public System.DateTime DateUtc { get; init; }

    /// <summary>The folder with the evidence, or null when there is none.</summary>
    public string? EvidenceFolder { get; init; }
}

/// <summary>One step that uses a definition.</summary>
/// <param name="Position">The step in the feature file.</param>
/// <param name="Text">The sentence after the placeholders were replaced.</param>
/// <param name="IsAmbiguous">True when another definition also accepts the step, so the case cannot run.</param>
public sealed record StepUsage(SourcePosition Position, string Text, bool IsAmbiguous);

/// <summary>One case with at least one step that uses a definition.</summary>
public sealed class CaseUsage
{
    /// <summary>Absolute path of the feature file.</summary>
    public required string FeaturePath { get; init; }

    public required string FeatureName { get; init; }

    public required string CaseId { get; init; }

    public required string Title { get; init; }

    /// <summary>The line of the scenario, or of the examples row.</summary>
    public required int Line { get; init; }

    public required IReadOnlyList<StepUsage> Steps { get; init; }

    /// <summary>The last result, or null when the case did not run.</summary>
    public CaseResult? Result { get; init; }
}

/// <summary>A definition with the cases that use it.</summary>
public sealed class DefinitionUsages
{
    public required DefinitionInfo Definition { get; init; }

    /// <summary>The place after the closing parenthesis of the call.</summary>
    public required SourcePosition End { get; init; }

    public required string ContextType { get; init; }

    /// <summary>Ordered by feature and by the place in the file. Each row of an outline is one case.</summary>
    public required IReadOnlyList<CaseUsage> Cases { get; init; }
}

/// <summary>Answer to <c>usages/list</c>: the definitions of one C# file, in file order.</summary>
public sealed class UsageListResult
{
    /// <summary>True when some features may be missing, so the counts can be too low.</summary>
    public required bool IsPartial { get; init; }

    public required IReadOnlyList<DefinitionUsages> Definitions { get; init; }
}

/// <summary>A case with the last result, for the text above its scenario.</summary>
/// <param name="CaseId">The ID of the case.</param>
/// <param name="ScenarioLine">The line of the scenario. All rows of an outline have the same one.</param>
/// <param name="Result">The last result, or null when the case did not run.</param>
public sealed record CaseResultInfo(string CaseId, int ScenarioLine, CaseResult? Result);

/// <summary>Answer to <c>results/list</c>: the cases of one feature. The result is null when a case did not run.</summary>
public sealed class ResultListResult
{
    public required IReadOnlyList<CaseResultInfo> Cases { get; init; }
}

/// <summary>Asks for the edits that change the sentence of a definition.</summary>
public sealed class RenameSentenceRequest
{
    /// <summary>The definition, as <c>usages/list</c> returned it.</summary>
    public required SourcePosition Definition { get; init; }

    /// <summary>The sentence that the user saw. The request is refused when the definition has another one now.</summary>
    public required string OldText { get; init; }

    public required string NewText { get; init; }
}

/// <summary>A part of a file to replace. Lines and columns start at 1, and the end is not included.</summary>
public sealed record TextEditInfo(int Line, int Column, int EndLine, int EndColumn, string NewText);

/// <summary>The edits of one file.</summary>
public sealed class FileEditInfo
{
    /// <summary>Absolute path of the file.</summary>
    public required string Path { get; init; }

    /// <summary>The text that the edits belong to. Do not apply them to another one.</summary>
    public required string OriginalText { get; init; }

    /// <summary>In file order, without overlaps.</summary>
    public required IReadOnlyList<TextEditInfo> Edits { get; init; }
}

/// <summary>Answer to <c>sentences/rename</c>.</summary>
public sealed class RenameSentenceResult
{
    /// <summary>Why nothing can change, or <see cref="RenameRefusal.None"/>.</summary>
    public required RenameRefusal Refusal { get; init; }

    public required IReadOnlyList<FileEditInfo> Files { get; init; }
}
