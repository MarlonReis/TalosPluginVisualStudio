using System;
using System.IO;
using System.Text.Json;

namespace TalosStep.VisualStudio.About;

/// <summary>Finds out whether a solution brings its own .NET SDK, which any "dotnet" command in that folder would run.</summary>
internal static class SdkFolders
{
    /// <summary>Reads the same file as "dotnet": the nearest global.json. A file that cannot be read counts as one that names folders.</summary>
    public static bool AreNamed(string? folder)
    {
        for (DirectoryInfo? place = folder is null ? null : new DirectoryInfo(folder); place is not null; place = place.Parent)
        {
            string file = Path.Combine(place.FullName, "global.json");
            if (!File.Exists(file))
            {
                continue;
            }

            try
            {
                using JsonDocument json = JsonDocument.Parse(
                    File.ReadAllText(file), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                return json.RootElement.TryGetProperty("sdk", out JsonElement sdk) && sdk.TryGetProperty("paths", out _);
            }
            catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                return true;
            }
        }

        return false;
    }
}
