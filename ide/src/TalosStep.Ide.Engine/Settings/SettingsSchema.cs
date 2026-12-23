using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TalosStep.Ide.Engine.Settings;

/// <summary>Writes the JSON Schema of <c>talosstep.json</c> from the rules of the framework, for the text editor.</summary>
public static class SettingsSchema
{
    private static readonly Dictionary<string, string> _descriptions = new()
    {
        ["application"] = "The absolute path of the .exe file to test.",
        ["mainWindow"] = "The exact title of the main window.",
        ["readyControl"] = "The control that shows that the application is ready. #id is an automation ID. Any other text is the exact accessible name.",
        ["openTimeoutMs"] = "The time to find the main window, in milliseconds.",
        ["stepTimeoutMs"] = "The time of one step with its retries, in milliseconds.",
        ["attemptTimeoutMs"] = "The time of the whole attempt, in milliseconds.",
        ["pollMs"] = "The pause between two queries, in milliseconds.",
        ["screenshotOnFailure"] = "Keeps a picture of a failed attempt.",
        ["video"] = "When a video is kept.",
        ["evidenceRequired"] = "Missing evidence fails an attempt that would pass.",
        ["evidenceDirectory"] = "The absolute root folder of the evidence. The default is artifacts/evidence in the working directory.",
        ["framesPerSecond"] = "The frames recorded in each second.",
        ["queueCapacity"] = "The frames that can wait to be written.",
        ["finalizationTimeoutMs"] = "The time to finish the video or the last picture, in milliseconds.",
    };

    public static string Create()
    {
        TalosStep.Settings defaults = new();
        JsonObject properties = [];
        foreach (SettingField field in SettingFields.All)
        {
            JsonObject property = new() { ["description"] = _descriptions[field.Name] };
            switch (field.Kind)
            {
                case SettingKind.Milliseconds or SettingKind.Count:
                    property["type"] = "integer";
                    property["minimum"] = field.Minimum;
                    property["maximum"] = field.Maximum;
                    property["default"] = (int)field.Value(defaults)!;
                    break;
                case SettingKind.Flag:
                    property["type"] = "boolean";
                    property["default"] = (bool)field.Value(defaults)!;
                    break;
                case SettingKind.Choice:
                    property["enum"] = new JsonArray([.. Array.ConvertAll(Enum.GetNames<Recording>(), name => JsonValue.Create(name))]);
                    property["default"] = field.Value(defaults)!.ToString();
                    break;
                default:
                    property["type"] = "string";
                    break;
            }

            properties[field.Name] = property;
        }

        return new JsonObject
        {
            ["$schema"] = "http://json-schema.org/draft-07/schema#",
            ["title"] = "TalosStep settings",
            ["type"] = "object",
            ["additionalProperties"] = false,
            ["properties"] = properties,
        }.ToJsonString(new JsonSerializerOptions { WriteIndented = true, NewLine = "\n" }) + "\n";
    }
}
