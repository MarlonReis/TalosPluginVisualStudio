using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Settings;

/// <summary>Reads and writes <c>talosstep.json</c>.</summary>
internal static class SettingsFile
{
    private static readonly UTF8Encoding _encoding = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>Returns the text without its byte order mark, or null when there is no file.</summary>
    /// <exception cref="EngineException">The file cannot be read as UTF-8.</exception>
    public static async Task<string?> ReadAsync(string path, CancellationToken cancellationToken) =>
        await LoadAsync(path, cancellationToken).ConfigureAwait(false) is { } file ? file.Text
            : throw new EngineException(ProtocolErrorCodes.InvalidDocument, "The settings file cannot be read as UTF-8.");

    public static async Task<SaveSettingsResult> SaveAsync(SaveSettingsRequest request, CancellationToken cancellationToken)
    {
        if (await LoadAsync(request.Path, cancellationToken).ConfigureAwait(false) is not { } file)
        {
            return new SaveSettingsResult(SaveStatus.Unavailable);
        }

        if (file.Text != request.KnownText && !request.AcceptOtherChanges)
        {
            return new SaveSettingsResult(SaveStatus.ChangedOutside);
        }

        string text = string.IsNullOrWhiteSpace(file.Text) ? "{\n}\n" : file.Text;
        foreach (SettingChange change in request.Changes)
        {
            SettingsJson json = SettingsJson.Parse(text);
            if (!json.CanEdit)
            {
                return new SaveSettingsResult(SaveStatus.Malformed);
            }

            SettingField? field = SettingFields.All.FirstOrDefault(item => item.Name == change.Name);
            if (change.Value is null)
            {
                text = json.Remove(change.Name);
            }
            else if (field is not null && SettingsAnalyzer.ToJson(field, change.Value) is { } value)
            {
                text = json.Set(field.Name, value);
            }
            else
            {
                return new SaveSettingsResult(SaveStatus.InvalidValue, change.Name);
            }
        }

        try
        {
            await File.WriteAllTextAsync(request.Path, text, new UTF8Encoding(file.HasMark), cancellationToken).ConfigureAwait(false);
            return new SaveSettingsResult(SaveStatus.Saved);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new SaveSettingsResult(SaveStatus.Unavailable);
        }
    }

    private static async Task<(string? Text, bool HasMark)?> LoadAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            byte[] bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
            bool hasMark = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble);
            return (_encoding.GetString(bytes.AsSpan(hasMark ? Encoding.UTF8.Preamble.Length : 0)), hasMark);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return (null, false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            return null;
        }
    }
}
