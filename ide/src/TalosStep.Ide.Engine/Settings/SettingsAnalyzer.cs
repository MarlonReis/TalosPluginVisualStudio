using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Settings;

/// <summary>
/// Explains what a test would read. Every value and every rule comes from <see cref="TalosStep.Settings"/> and
/// <see cref="SettingFields"/> of the framework. Here is only the question of which source supplied it.
/// </summary>
internal static class SettingsAnalyzer
{
    /// <param name="text">The file, or null when there is none.</param>
    /// <param name="variable">Returns an environment variable that the tests will receive.</param>
    /// <param name="code">The calls in C#.</param>
    /// <param name="workingFolder">The folder where the tests start. The default evidence folder is below it.</param>
    /// <param name="isCodePartial">True when calls may be missing in <paramref name="code"/>.</param>
    public static SettingsResult Analyze(string? text, Func<string, string?> variable, ImmutableArray<CodeSetting> code, string workingFolder, bool isCodePartial)
    {
        SettingsJson json = SettingsJson.Parse(text ?? "{}");
        return new SettingsResult
        {
            Text = text,
            Settings = [.. SettingFields.All.Select(field => Explain(field, json, variable, code.Where(call => call.Name == field.Name), workingFolder))],
            UnknownKeys = [.. json.Entries.Select(entry => entry.Name).Where(name => !SettingFields.All.Any(field => field.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))],
            Mistake = json.Mistake,
            HasComments = json.HasComments,
            IsCodePartial = isCodePartial,
        };
    }

    /// <summary>Writes a value as the file needs it, or returns null when the setting does not accept it.</summary>
    public static string? ToJson(SettingField field, string value)
    {
        string json = field.Kind switch
        {
            SettingKind.Flag => value is "true" or "false" ? value : string.Empty,
            SettingKind.Milliseconds or SettingKind.Count =>
                int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int number) ? number.ToString(CultureInfo.InvariantCulture) : string.Empty,
            _ => JsonSerializer.Serialize(value, _readable),
        };
        // A path or a title can be right on another machine, so only what no machine accepts is refused.
        bool isPortable = field.Kind is SettingKind.Executable or SettingKind.Text or SettingKind.Folder;
        return json.Length > 0 && Read(field, json) is { } settings && (isPortable || field.Accepts(settings)) ? json : null;
    }

    /// <summary>The value of a setting as the user writes it.</summary>
    internal static string? TextOf(object? value) => value switch
    {
        bool flag => flag ? "true" : "false",
        IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
        _ => (string?)value,
    };

    private static readonly JsonSerializerOptions _readable = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static SettingInfo Explain(
        SettingField field, SettingsJson json, Func<string, string?> variable, IEnumerable<CodeSetting> code, string workingFolder)
    {
        TalosStep.Settings current = DefaultsIn(workingFolder);
        string? defaultValue = TextOf(field.Value(current));
        SettingOrigin origin = SettingOrigin.Default;
        SettingProblem problem = SettingProblem.None;
        JsonEntry? entry = json.Find(field.Name);
        if (entry is not null)
        {
            origin = SettingOrigin.File;
            TalosStep.Settings? read = Read(field, entry.Value);
            problem = read is null ? SettingProblem.WrongType : problem;
            current = read ?? current;
        }

        if (variable(field.Variable) is { } supplied)
        {
            origin = SettingOrigin.Variable;
            TalosStep.Settings? read = ReadVariable(field, supplied);
            // A value of the wrong type in the file stops the framework before it looks at a variable.
            problem = problem == SettingProblem.None && read is null ? SettingProblem.UnreadableVariable : problem;
            current = read ?? current;
        }

        CodeSetting[] calls = [.. code];
        string? value = TextOf(field.Value(current));
        if (calls.Length > 0)
        {
            string?[] values = [.. calls.Select(call => call.Value).Distinct()];
            value = values is [{ } constant] ? constant : null;
            origin = value is null ? SettingOrigin.SetInCode : SettingOrigin.Code;
            current = value is not null && ToValue(field, value) is { } read ? read : current;
        }

        bool isKnown = origin != SettingOrigin.SetInCode && problem == SettingProblem.None;
        return new SettingInfo
        {
            Name = field.Name,
            Kind = Enum.Parse<SettingValueKind>(field.Kind.ToString()),
            Variable = field.Variable,
            Default = defaultValue,
            Minimum = field.Minimum,
            Maximum = field.Maximum,
            Choices = field.Kind == SettingKind.Choice ? Enum.GetNames<Recording>() : [],
            FileValue = entry is null ? null : Plain(entry.Value),
            Value = value,
            Origin = origin,
            Problem = isKnown && !field.Accepts(current) ? ProblemOf(field.Kind, value) : problem,
            Places = [.. calls.Select(call => call.Place)],
        };
    }

    /// <summary>The defaults of the framework, as if this process had started in the folder of the tests.</summary>
    private static TalosStep.Settings DefaultsIn(string folder)
    {
        TalosStep.Settings defaults = new();
        return defaults with { EvidenceDirectory = Path.GetFullPath(Path.GetRelativePath(Environment.CurrentDirectory, defaults.EvidenceDirectory), folder) };
    }

    private static SettingProblem ProblemOf(SettingKind kind, string? value) => kind switch
    {
        _ when value is null => SettingProblem.Missing,
        SettingKind.Executable => SettingProblem.NotAnExecutable,
        SettingKind.Text => SettingProblem.Missing,
        SettingKind.Folder => SettingProblem.NotAbsolute,
        _ => SettingProblem.OutOfRange,
    };

    /// <summary>A string without its quotation marks. Any other value as it is.</summary>
    private static string Plain(string json) => json.StartsWith('"') ? JsonSerializer.Deserialize<string>(json)! : json;

    private static TalosStep.Settings? ToValue(SettingField field, string value) =>
        Read(field, field.Kind is SettingKind.Flag or SettingKind.Milliseconds or SettingKind.Count ? value : JsonSerializer.Serialize(value));

    /// <summary>Lets the framework read one key alone, so that a mistake in another one does not hide this one.</summary>
    private static TalosStep.Settings? Read(SettingField field, string json)
    {
        try
        {
            return TalosStep.Settings.Read($"{{\"{field.Name}\":{json}}}", _ => null);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static TalosStep.Settings? ReadVariable(SettingField field, string value)
    {
        try
        {
            return TalosStep.Settings.Read(null, name => name == field.Variable ? value : null);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
