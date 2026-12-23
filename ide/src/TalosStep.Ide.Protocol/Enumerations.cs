using System.Text.Json.Serialization;

namespace TalosStep.Ide.Protocol;

/// <summary>Ordered from the least to the most severe.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DiagnosticSeverity>))]
public enum DiagnosticSeverity
{
    Information,
    Warning,
    Error,
}

[JsonConverter(typeof(JsonStringEnumConverter<DiagnosticCode>))]
public enum DiagnosticCode
{
    /// <summary>The lexer or the parser refused a line.</summary>
    Syntax,

    /// <summary>A scenario has no steps, or an outline has no usable examples.</summary>
    Structure,

    /// <summary>The language directive names a dialect that is not <c>en</c>.</summary>
    Language,

    /// <summary>A placeholder has no column in the examples.</summary>
    Example,

    /// <summary>The <c>caseId</c> cell of an examples row is blank.</summary>
    BlankCaseId,

    /// <summary>The case ID was already used.</summary>
    DuplicateCaseId,

    /// <summary>The file cannot be opened or is not UTF-8.</summary>
    Unreadable,

    /// <summary>The file is larger than the limit of the analysis.</summary>
    TooLarge,
}

/// <summary>The three signatures that register a step.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DefinitionForm>))]
public enum DefinitionForm
{
    /// <summary><c>Define(string, Action&lt;T, Step&gt;)</c>: the exact sentence.</summary>
    Sentence,

    /// <summary><c>DefineAsync(string, Func&lt;T, Step, CancellationToken, Task&gt;)</c>: the exact sentence.</summary>
    AsyncSentence,

    /// <summary><c>Define&lt;TArgument&gt;(string, convert, execute)</c>: a regular expression.</summary>
    Pattern,
}

[JsonConverter(typeof(JsonStringEnumConverter<DefinitionStatus>))]
public enum DefinitionStatus
{
    Resolved,

    /// <summary>The text only exists at run time.</summary>
    Unresolved,

    /// <summary>The text is not a valid regular expression.</summary>
    InvalidPattern,
}

[JsonConverter(typeof(JsonStringEnumConverter<StepStatus>))]
public enum StepStatus
{
    /// <summary>Exactly one definition.</summary>
    Matched,
    Undefined,

    /// <summary>More than one definition in the same registry.</summary>
    Ambiguous,

    /// <summary>A pattern needed more than 250 ms, which makes the framework fail.</summary>
    TimedOut,
}

/// <summary>How a case ended.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CaseOutcome>))]
public enum CaseOutcome
{
    Passed,
    Failed,
    Skipped,

    /// <summary>The user stopped the run before the case ended.</summary>
    Cancelled,

    /// <summary>The project did not compile, so the case did not run.</summary>
    BuildFailed,

    /// <summary>The test program has no test with this ID.</summary>
    NotFound,

    /// <summary>The run ended without a result for the case.</summary>
    Unknown,
}

/// <summary>Why a sentence cannot be renamed safely.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RenameRefusal>))]
public enum RenameRefusal
{
    /// <summary>The rename is possible.</summary>
    None,

    /// <summary>The place has no definition, or it changed since the analysis.</summary>
    NotFound,

    /// <summary>The definition is a regular expression, so no single sentence can replace it.</summary>
    Pattern,

    /// <summary>The sentence is not written as a string literal in the call.</summary>
    NotLiteral,

    /// <summary>It is not certain which registry a feature uses, or whether the definition runs.</summary>
    UncertainAssociation,

    /// <summary>More than one definition accepts a step.</summary>
    Ambiguous,

    /// <summary>A step of an outline gets the sentence from a placeholder.</summary>
    Placeholder,

    /// <summary>A feature of the project has errors, so some steps may be hidden.</summary>
    InvalidFeature,

    /// <summary>The new sentence is blank, has more than one line, has spaces around it, or has a placeholder.</summary>
    InvalidText,

    /// <summary>Another definition of the same registry already accepts the new sentence.</summary>
    AlreadyDefined,
}
