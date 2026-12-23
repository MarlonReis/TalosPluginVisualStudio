using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using TalosStep.Ide.Protocol;
using TalosStep.VisualStudio.Resources;

namespace TalosStep.VisualStudio.Configuration;

/// <summary>Explains the settings in the language of the user.</summary>
internal static class SettingText
{
    public static string Label(SettingInfo setting) => Strings.Get("Setting_" + setting.Name);

    public static string Help(SettingInfo setting) => setting.Kind switch
    {
        SettingValueKind.Text => Strings.Get("Help_" + setting.Name),
        SettingValueKind.Executable => Strings.Get("Help_Executable"),
        SettingValueKind.Milliseconds or SettingValueKind.Count => Format("Help_" + setting.Kind, setting.Minimum, setting.Maximum, setting.Default),
        SettingValueKind.Folder => Format("Help_Folder", setting.Default),
        _ => Format("Help_Flag", Value(setting, setting.Default)),
    };

    /// <summary>The value in use as the user reads it.</summary>
    public static string InUse(SettingInfo setting) =>
        setting.Origin == SettingOrigin.SetInCode ? Strings.SetInCode : Value(setting, setting.Value);

    public static string Origin(SettingInfo setting) => setting.Origin switch
    {
        SettingOrigin.Variable => Format("Origin_Variable", setting.Variable),
        SettingOrigin.Code or SettingOrigin.SetInCode => Format("Origin_Code", Path.GetFileName(setting.Places[0].Path), setting.Places[0].Line),
        _ => Strings.Get("Origin_" + setting.Origin),
    };

    public static string Problem(SettingInfo setting) => setting.Problem switch
    {
        SettingProblem.None => string.Empty,
        SettingProblem.OutOfRange => Format("Problem_OutOfRange", setting.Minimum, setting.Maximum),
        _ => Strings.Get("Problem_" + setting.Problem),
    };

    /// <summary>The choices of a setting that is not free text. The first one leaves the key out of the file.</summary>
    public static IReadOnlyList<SettingChoice> Choices(SettingInfo setting)
    {
        IEnumerable<string> values = setting.Kind == SettingValueKind.Flag ? ["true", "false"] : setting.Choices;
        return [new SettingChoice(string.Empty, Strings.NotInFile), .. values.Select(value => new SettingChoice(value, Value(setting, value)))];
    }

    /// <summary>Everything that is wrong with the file itself.</summary>
    public static string Message(SettingsResult result)
    {
        List<string> lines = [];
        if (result.HasComments)
        {
            lines.Add(Strings.SettingsComments);
        }
        else if (result.Mistake is { } mistake)
        {
            lines.Add(Format(nameof(Strings.SettingsMistake), mistake.Line, mistake.Column));
        }

        if (result.UnknownKeys.Count != 0)
        {
            lines.Add(Format(nameof(Strings.SettingsUnknown), string.Join(", ", result.UnknownKeys)));
        }

        if (result.IsCodePartial)
        {
            lines.Add(Strings.SettingsCodePartial);
        }

        return string.Join(Environment.NewLine, lines);
    }

    public static string Format(string key, params object?[] values) => string.Format(CultureInfo.CurrentCulture, Strings.Get(key), values);

    private static string Value(SettingInfo setting, string? value) => (setting.Kind, value) switch
    {
        (_, null) => Strings.NoValueInUse,
        (SettingValueKind.Flag, _) => value == "true" ? Strings.YesValue : Strings.NoValue,
        (SettingValueKind.Choice, _) => Strings.Get("Video_" + value),
        (SettingValueKind.Milliseconds, _) => value + " ms",
        _ => value,
    };
}
