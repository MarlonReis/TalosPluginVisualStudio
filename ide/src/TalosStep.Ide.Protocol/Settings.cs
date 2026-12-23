using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace TalosStep.Ide.Protocol;

/// <summary>What a setting of <c>talosstep.json</c> holds.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SettingValueKind>))]
public enum SettingValueKind
{
    /// <summary>The absolute path of an existing <c>.exe</c> file.</summary>
    Executable,
    Text,
    Milliseconds,
    Count,
    Flag,

    /// <summary>One of <see cref="SettingInfo.Choices"/>.</summary>
    Choice,

    /// <summary>An absolute folder.</summary>
    Folder,
}

/// <summary>Where the value in use comes from, from the weakest to the strongest source.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SettingOrigin>))]
public enum SettingOrigin
{
    Default,
    File,
    Variable,

    /// <summary>A call in C# with a constant.</summary>
    Code,

    /// <summary>A call in C# whose value is only known while the test runs. The value is null.</summary>
    SetInCode,
}

/// <summary>Why <c>Talos.Configure()</c> or <c>Build()</c> would refuse a value.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SettingProblem>))]
public enum SettingProblem
{
    None,

    /// <summary>The value in the file has the wrong type.</summary>
    WrongType,

    /// <summary>The environment variable cannot be read.</summary>
    UnreadableVariable,
    OutOfRange,

    /// <summary>The application is not the absolute path of an existing <c>.exe</c> file.</summary>
    NotAnExecutable,

    /// <summary>The value is empty and the desktop needs it.</summary>
    Missing,
    NotAbsolute,
}

/// <summary>One setting with its rule, its value in the file and its value in use.</summary>
public sealed class SettingInfo
{
    public required string Name { get; init; }

    public required SettingValueKind Kind { get; init; }

    /// <summary>The name of the environment variable.</summary>
    public required string Variable { get; init; }

    /// <summary>The default as text, or null when there is none.</summary>
    public string? Default { get; init; }

    public int Minimum { get; init; }

    public int Maximum { get; init; }

    public IReadOnlyList<string> Choices { get; init; } = [];

    /// <summary>The value in the file as text, or null when the file does not have the key.</summary>
    public string? FileValue { get; init; }

    /// <summary>The value that a test uses, or null when it has none or when only the run knows it.</summary>
    public string? Value { get; init; }

    public required SettingOrigin Origin { get; init; }

    public required SettingProblem Problem { get; init; }

    /// <summary>The calls in C# that set it.</summary>
    public IReadOnlyList<SourcePosition> Places { get; init; } = [];
}

/// <summary>A JSON mistake that stops <c>Talos.Configure()</c>. Lines and columns start at 1.</summary>
public sealed record JsonProblem(int Line, int Column);

/// <summary>Asks for the settings of one file.</summary>
public sealed class ReadSettingsRequest
{
    /// <summary>Absolute path of <c>talosstep.json</c>. The file may be missing.</summary>
    public required string Path { get; init; }
}

/// <summary>The state of a settings file.</summary>
public sealed class SettingsResult
{
    /// <summary>The text on disk, or null when there is no file.</summary>
    public string? Text { get; init; }

    public required IReadOnlyList<SettingInfo> Settings { get; init; }

    /// <summary>Keys that the framework does not know. It refuses the whole file because of them.</summary>
    public required IReadOnlyList<string> UnknownKeys { get; init; }

    /// <summary>The first mistake of the text, or null.</summary>
    public JsonProblem? Mistake { get; init; }

    /// <summary>True when the file has comments. An editor accepts them and the framework does not.</summary>
    public bool HasComments { get; init; }

    /// <summary>True when the project of the file could not be read, so calls in C# may be missing.</summary>
    public bool IsCodePartial { get; init; }
}

/// <summary>A new value for one setting, or null to remove the key.</summary>
public sealed record SettingChange(string Name, string? Value);

/// <summary>Writes some settings and leaves the rest of the file as it is.</summary>
public sealed class SaveSettingsRequest
{
    public required string Path { get; init; }

    /// <summary>The text that the user saw. See <see cref="SettingsResult.Text"/>.</summary>
    public string? KnownText { get; init; }

    public required IReadOnlyList<SettingChange> Changes { get; init; }

    /// <summary>True to apply the changes to the current text even when it is not <see cref="KnownText"/>.</summary>
    public bool AcceptOtherChanges { get; init; }
}

/// <summary>How a save ended.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SaveStatus>))]
public enum SaveStatus
{
    Saved,

    /// <summary>Another program changed the file. Nothing was written.</summary>
    ChangedOutside,

    /// <summary>A new value is not valid. Nothing was written.</summary>
    InvalidValue,

    /// <summary>The text has a mistake, so the place of a value is not certain. Nothing was written.</summary>
    Malformed,

    /// <summary>The file cannot be read as UTF-8 or cannot be written.</summary>
    Unavailable,
}

/// <summary>The answer to <see cref="SaveSettingsRequest"/>.</summary>
/// <param name="Status">How it ended.</param>
/// <param name="Setting">The setting with the invalid value, or null.</param>
public sealed record SaveSettingsResult(SaveStatus Status, string? Setting = null);
