using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace TalosStep.Ide.Protocol;

/// <summary>A visible window of the current session.</summary>
/// <param name="Id">Names the window in later requests.</param>
/// <param name="Title">The text of the title bar.</param>
/// <param name="Process">The name of the process.</param>
/// <param name="ProcessId">The process.</param>
/// <param name="IsAccessible">False when the application runs with more rights than Visual Studio.</param>
public sealed record ScreenWindow(string Id, string Title, string Process, int ProcessId, bool IsAccessible);

/// <summary>The answer to <c>screen/windows</c>.</summary>
public sealed record ScreenWindowList(IReadOnlyList<ScreenWindow> Windows);

/// <summary>A panel or a dialog that must contain a control.</summary>
public sealed record ScreenScope(string Selector, bool IsDialog);

/// <summary>What a control can do, by its UI Automation patterns.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ControlPattern>))]
public enum ControlPattern
{
    Invoke,
    Value,
    Selection,
    SelectionItem,
    Toggle,
    Scroll,
    ExpandCollapse,
    Text,
}

/// <summary>One control. It never has the value of a field.</summary>
public sealed record ScreenControl
{
    /// <summary>Names the control while it exists.</summary>
    public required string Id { get; init; }

    public string Name { get; init; } = string.Empty;

    public string AutomationId { get; init; } = string.Empty;

    /// <summary>The control type, such as <c>Button</c>.</summary>
    public required string Type { get; init; }

    public bool IsEnabled { get; init; }

    public bool IsOffscreen { get; init; }

    public bool IsPassword { get; init; }

    public bool HasChildren { get; init; }
}

/// <summary>Asks for one level of the tree.</summary>
public sealed record ScreenChildrenRequest(string Window, string? Parent);

/// <summary>One level of the tree.</summary>
/// <param name="Controls">The controls, or an empty list.</param>
/// <param name="IsGone">The parent does not exist any more.</param>
/// <param name="IsPartial">The limit of items or of time was reached.</param>
public sealed record ScreenChildrenResult(IReadOnlyList<ScreenControl> Controls, bool IsGone, bool IsPartial);

/// <summary>Names one control.</summary>
public sealed record ScreenControlRequest(string Window, string Control)
{
    /// <summary>The AutomationIds that the suite masks.</summary>
    public IReadOnlyList<string> Masks { get; init; } = [];
}

/// <summary>Everything about one control that the panel shows.</summary>
public sealed record ControlDetail
{
    public required ScreenControl Control { get; init; }

    /// <summary>What contains the control, from the outside in, without the window and the dialog.</summary>
    public IReadOnlyList<ScreenControl> Ancestors { get; init; } = [];

    /// <summary>The dialog that contains the control, or null for the main window.</summary>
    public ScreenControl? Dialog { get; init; }

    public IReadOnlyList<ControlPattern> Patterns { get; init; } = [];

    public bool IsReadOnly { get; init; }
}

/// <summary>What the user should know before using a selector.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SelectorWarning>))]
public enum SelectorWarning
{
    /// <summary>The AutomationId looks generated, so it can change with the next build.</summary>
    GeneratedId,

    /// <summary>The name can change with the language of the application.</summary>
    DependsOnLanguage,

    /// <summary><c>steps.jsonl</c> does not show this selector.</summary>
    HiddenInEvidence,
}

/// <summary>A selector that finds exactly the control.</summary>
public sealed record SelectorSuggestion(string Selector, IReadOnlyList<ScreenScope> Scopes, IReadOnlyList<SelectorWarning> Warnings);

/// <summary>One control with its selectors.</summary>
/// <param name="Detail">The control, or null when it does not exist any more.</param>
/// <param name="Suggestions">Best first. Each one was tested. Empty means that the application needs an AutomationId.</param>
/// <param name="Commands">The commands of TalosStep that work with the control.</param>
public sealed record InspectionResult(ControlDetail? Detail, IReadOnlyList<SelectorSuggestion> Suggestions, IReadOnlyList<string> Commands);

/// <summary>Asks which controls a selector finds.</summary>
public sealed record SelectorRequest(string Window, string Selector, IReadOnlyList<ScreenScope> Scopes)
{
    public IReadOnlyList<string> Masks { get; init; } = [];
}

/// <summary>What the framework would do with a selector.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SelectorStatus>))]
public enum SelectorStatus
{
    /// <summary>Exactly one control.</summary>
    Found,

    /// <summary>No control yet. A step waits until its time limit.</summary>
    Waiting,

    /// <summary>A panel or a dialog does not exist yet. A step waits.</summary>
    ScopeMissing,

    /// <summary>More than one control. A step fails with <c>AmbiguousElement</c> and sends no input.</summary>
    Ambiguous,

    /// <summary>More than one panel or dialog fits.</summary>
    ScopeAmbiguous,

    /// <summary>A blank selector or scope.</summary>
    Invalid,
}

/// <summary>The controls that a selector finds.</summary>
public sealed record SelectorResult(SelectorStatus Status, IReadOnlyList<ScreenControl> Matches)
{
    public IReadOnlyList<SelectorWarning> Warnings { get; init; } = [];
}

/// <summary>Marks controls on the screen. An empty list removes the marks.</summary>
public sealed record HighlightRequest(string Window, IReadOnlyList<string> Controls);

/// <summary>Names one window.</summary>
public sealed record ScreenWindowRequest(string Window);

/// <summary>Asks for the picture of a window.</summary>
/// <param name="Window">The window.</param>
/// <param name="Control">The control to mark, or null.</param>
/// <param name="Masks">The AutomationIds that the suite masks.</param>
public sealed record PictureRequest(string Window, string? Control, IReadOnlyList<string> Masks);

/// <summary>A picture whose private fields are covered.</summary>
/// <param name="Png">The bytes, or null when the window cannot be shown safely.</param>
public sealed record PictureResult(byte[]? Png);

/// <summary>The control that the user chose.</summary>
/// <param name="Control">The control, or null when the user cancelled.</param>
public sealed record PickResult(string? Control);
