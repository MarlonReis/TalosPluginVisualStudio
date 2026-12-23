using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace TalosStep.Ide.Protocol;

/// <summary>A command of TalosStep that the recorder can write.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<TestCommand>))]
public enum TestCommand
{
    Click,
    Fill,
    Select,
    SetChecked,
    Scroll,
    ShouldDisplay,
    ShouldNotDisplay,
    ShouldHaveValue,
    ShouldBeEnabled,
}

/// <summary>One command of a recording.</summary>
public sealed record RecordedStep
{
    /// <summary>Names the step in later requests.</summary>
    public int Number { get; init; }

    public required TestCommand Command { get; init; }

    public required string Selector { get; init; }

    public IReadOnlyList<ScreenScope> Scopes { get; init; } = [];

    /// <summary>The item, <c>true</c> or <c>false</c>, or the percentage. For a text, only a value that the user included.</summary>
    public string? Argument { get; init; }

    /// <summary>The step has a text that the user must fill in or include.</summary>
    public bool NeedsValue { get; init; }

    /// <summary>The text belongs to a password field, so it was never read.</summary>
    public bool IsSecret { get; init; }

    /// <summary>The name of the control, for the name of a constant.</summary>
    public string Control { get; init; } = string.Empty;
}

/// <summary>Why something is not in the recording.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DoubtReason>))]
public enum DoubtReason
{
    /// <summary>The application may have caused it.</summary>
    NotByPerson,

    /// <summary>No selector finds only this control.</summary>
    NoSelector,

    /// <summary>The control disappeared before it could be read.</summary>
    Gone,

    /// <summary>A check cannot have a panel or a dialog, and the control needs one.</summary>
    CheckNeedsScope,
}

/// <summary>Something that the user must decide.</summary>
public sealed record RecordingDoubt(TestCommand Command, string Control, DoubtReason Reason);

/// <summary>A recording, during it and after it.</summary>
public sealed record RecordingState(bool IsActive, IReadOnlyList<RecordedStep> Steps, IReadOnlyList<RecordingDoubt> Doubts)
{
    /// <summary>Without a check, the result is not a test.</summary>
    public bool HasCheck { get; init; }
}

/// <summary>Starts a recording of one window and its dialogs.</summary>
public sealed record StartRecordingRequest(string Window, IReadOnlyList<string> Masks);

/// <summary>Adds a check for a control.</summary>
public sealed record AddCheckRequest(string Control, TestCommand Check);

/// <summary>Names one step of the recording.</summary>
public sealed record RecordedStepRequest(int Number);

/// <summary>The form of a generated test.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<TestStyle>))]
public enum TestStyle
{
    Fluent,
    Gherkin,
}

/// <summary>Why code was not written or inserted.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<EditRefusal>))]
public enum EditRefusal
{
    None,

    /// <summary>The file belongs to no project that uses TalosStep.</summary>
    NoProject,

    /// <summary>The recording has no step.</summary>
    NothingRecorded,

    /// <summary>The cursor is not inside a class.</summary>
    NotInClass,

    /// <summary>The cursor is not in a chain of TalosStep commands.</summary>
    NotInChain,

    /// <summary>An action is not possible in a <c>Then</c>, and a check is not possible in the other steps.</summary>
    WrongStep,

    /// <summary>A check cannot have a panel or a dialog.</summary>
    ScopedCheck,

    /// <summary>The project has no <c>Bindings</c> that can receive the definitions.</summary>
    NoRegistry,

    /// <summary>The code has a syntax error.</summary>
    InvalidCode,

    /// <summary>The feature file, or the scenario, has an error.</summary>
    InvalidFeature,
}

/// <summary>Asks for the code of a recording.</summary>
public sealed record WriteTestRequest
{
    /// <summary>The open C# or feature file.</summary>
    public required string Path { get; init; }

    public required TestStyle Style { get; init; }

    public required string CaseId { get; init; }

    public required string Title { get; init; }

    /// <summary>The title of the window that was recorded.</summary>
    public required string Window { get; init; }

    public required IReadOnlyList<RecordedStep> Steps { get; init; }
}

/// <summary>Code that the user can change before it is inserted.</summary>
/// <param name="Refusal">Why there is no code.</param>
/// <param name="Code">A C# method or a scenario.</param>
/// <param name="Definitions">The new step definitions, or an empty text.</param>
/// <param name="Reused">The sentences that already have a definition.</param>
public sealed record WriteTestResult(EditRefusal Refusal, string Code, string Definitions, IReadOnlyList<string> Reused);

/// <summary>Inserts the code that the user accepted.</summary>
public sealed record InsertTestRequest(string Path, int Line, TestStyle Style, string Code, string Definitions);

/// <summary>Adds one command at the cursor of a C# file.</summary>
public sealed record InsertCommandRequest(string Path, int Line, int Column, RecordedStep Step);

/// <summary>Edits that form one step of the undo history.</summary>
public sealed record EditResult(EditRefusal Refusal, IReadOnlyList<FileEditInfo> Files);

/// <summary>The AutomationIds that the suites of a project mask.</summary>
/// <param name="Ids">The known ones.</param>
/// <param name="IsCertain">False when code may mask more of them.</param>
public sealed record MaskList(IReadOnlyList<string> Ids, bool IsCertain);
