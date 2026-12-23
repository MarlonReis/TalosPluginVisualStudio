using System.Collections.Generic;

namespace TalosStep.Ide.Protocol;

/// <summary>A place in a file. Lines and columns start at 1.</summary>
public sealed record SourcePosition(string Path, int Line, int Column);

/// <summary>One problem of a feature file.</summary>
public sealed record DiagnosticInfo(
    SourcePosition Position,
    int EndColumn,
    DiagnosticCode Code,
    DiagnosticSeverity Severity,
    string Message)
{
    /// <summary>The first use of a repeated case ID, or null.</summary>
    public SourcePosition? Related { get; init; }
}

/// <summary>One case that can run by itself.</summary>
public sealed class CaseInfo
{
    public required string Id { get; init; }

    public required string Title { get; init; }

    public string? Rule { get; init; }

    public required IReadOnlyList<string> Tags { get; init; }

    public required int Line { get; init; }

    /// <summary>The line of the examples row, or null for a plain scenario.</summary>
    public int? ExampleLine { get; init; }
}

/// <summary>Answer to <c>features/analyze</c>.</summary>
public sealed class FeatureResult
{
    public required string Path { get; init; }

    /// <summary>The version that was analyzed. It can be newer than the requested one.</summary>
    public required int Version { get; init; }

    public string? Name { get; init; }

    /// <summary>False when the framework would refuse the file.</summary>
    public required bool IsValid { get; init; }

    /// <summary>In an invalid file, only the cases that no problem touches.</summary>
    public required IReadOnlyList<CaseInfo> Cases { get; init; }

    public required IReadOnlyList<DiagnosticInfo> Diagnostics { get; init; }
}

/// <summary>Answer to <c>features/list</c>.</summary>
public sealed class FeatureListResult
{
    /// <summary>True when the files came from the project folder and not from MSBuild, or when a limit left files out.</summary>
    public required bool IsPartial { get; init; }

    public required IReadOnlyList<FeatureResult> Features { get; init; }

    /// <summary>Case IDs that repeat in different files. The test generator refuses them.</summary>
    public required IReadOnlyList<DiagnosticInfo> Diagnostics { get; init; }
}

/// <summary>One call to <c>Define</c> or <c>DefineAsync</c>.</summary>
public sealed class DefinitionInfo
{
    public required SourcePosition Position { get; init; }

    public required DefinitionForm Form { get; init; }

    public required DefinitionStatus Status { get; init; }

    /// <summary>The sentence or the pattern, or null when it only exists at run time.</summary>
    public string? Text { get; init; }

    /// <summary>True when the call is inside a branch or a loop, so it may not run.</summary>
    public required bool IsConditional { get; init; }

    /// <summary>The source of the code that the step runs, as written, or null when the call is incomplete.</summary>
    public string? Command { get; init; }
}

/// <summary>One <c>Bindings&lt;T&gt;</c> object of the project.</summary>
public sealed class RegistryInfo
{
    /// <summary>Where the registry is created.</summary>
    public required SourcePosition Position { get; init; }

    /// <summary>The name of <c>T</c>.</summary>
    public required string ContextType { get; init; }

    /// <summary>False when code that could not be read may add more definitions.</summary>
    public required bool IsComplete { get; init; }

    public required IReadOnlyList<DefinitionInfo> Definitions { get; init; }
}

/// <summary>The registries of one target framework.</summary>
public sealed class TargetBindingsInfo
{
    /// <summary>For example <c>net10.0</c>. Empty when the project was not evaluated.</summary>
    public required string TargetFramework { get; init; }

    public required IReadOnlyList<RegistryInfo> Registries { get; init; }
}

/// <summary>Answer to <c>bindings/list</c>.</summary>
public sealed class BindingListResult
{
    public required bool IsPartial { get; init; }

    public required IReadOnlyList<TargetBindingsInfo> Targets { get; init; }
}

/// <summary>The definition of one step, or the reason why it has none.</summary>
public sealed class StepMatch
{
    /// <summary>The first case that has this step.</summary>
    public required string CaseId { get; init; }

    /// <summary>The step as written in the file.</summary>
    public required SourcePosition Position { get; init; }

    /// <summary>The text after the placeholders were replaced.</summary>
    public required string Text { get; init; }

    /// <summary>The examples row that gave this text, or null when the text is the same in every row.</summary>
    public int? ExampleLine { get; init; }

    public required StepStatus Status { get; init; }

    /// <summary>A problem that may be a limit of the analysis is a warning.</summary>
    public required DiagnosticSeverity Severity { get; init; }

    /// <summary>The target framework with the worst result.</summary>
    public required string TargetFramework { get; init; }

    public required IReadOnlyList<SourcePosition> Definitions { get; init; }
}

/// <summary>Answer to <c>steps/match</c>.</summary>
public sealed class StepMatchResult
{
    public required string Path { get; init; }

    public required int Version { get; init; }

    public required bool IsPartial { get; init; }

    /// <summary>False when no hand-written suite class names one registry, so all registries were used.</summary>
    public required bool IsAssociationCertain { get; init; }

    public required IReadOnlyList<StepMatch> Steps { get; init; }
}
