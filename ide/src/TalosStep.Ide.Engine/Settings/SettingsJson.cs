using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using System.Text.Json;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Settings;

/// <summary>One key of the file and the place of its value.</summary>
/// <param name="Name">The key as written.</param>
/// <param name="Value">The value as written.</param>
/// <param name="KeyStart">The character where the key starts.</param>
/// <param name="ValueStart">The character where the value starts.</param>
/// <param name="ValueEnd">The character after the value.</param>
internal sealed record JsonEntry(string Name, string Value, int KeyStart, int ValueStart, int ValueEnd);

/// <summary>
/// Reads the keys of <c>talosstep.json</c> with their places, so that a change touches one value and nothing else. It accepts comments and
/// trailing commas, because the user may have them, and says so.
/// </summary>
internal sealed class SettingsJson
{
    private static readonly JsonReaderOptions _tolerant = new() { CommentHandling = JsonCommentHandling.Allow, AllowTrailingCommas = true };

    private readonly string text;

    private SettingsJson(string text, bool canEdit, bool hasComments, JsonProblem? mistake, ImmutableArray<JsonEntry> entries, int open)
    {
        this.text = text;
        CanEdit = canEdit;
        HasComments = hasComments;
        Mistake = mistake;
        Entries = entries;
        Open = open;
    }

    /// <summary>False when the text is so broken that the places are not certain.</summary>
    public bool CanEdit { get; }

    public bool HasComments { get; }

    /// <summary>The first mistake for the framework, or null.</summary>
    public JsonProblem? Mistake { get; }

    /// <summary>The keys of the object, in the order of the file.</summary>
    public ImmutableArray<JsonEntry> Entries { get; }

    private int Open { get; }

    public static SettingsJson Parse(string text)
    {
        JsonProblem? mistake = FindMistake(text);
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        List<JsonEntry> entries = [];
        bool hasComments = false;
        int open = 0;
        try
        {
            Utf8JsonReader reader = new(bytes, _tolerant);
            string name = string.Empty;
            long key = 0;
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.Comment)
                {
                    hasComments = true;
                }
                else if (reader.CurrentDepth == 0 && reader.TokenType == JsonTokenType.StartObject)
                {
                    open = Characters(reader.TokenStartIndex) + 1;
                }
                else if (reader.CurrentDepth == 1 && reader.TokenType == JsonTokenType.PropertyName)
                {
                    (name, key) = (reader.GetString()!, reader.TokenStartIndex);
                }
                else if (reader.CurrentDepth == 1 && open > 0)
                {
                    int start = Characters(reader.TokenStartIndex);
                    // A comment inside a list or an object is not reported. The framework refuses those values anyway.
                    reader.Skip();
                    int end = Characters(reader.BytesConsumed);
                    entries.Add(new JsonEntry(name, text[start..end], Characters(key), start, end));
                }
            }

            return new SettingsJson(text, open > 0, hasComments, mistake, [.. entries], open);
        }
        catch (JsonException)
        {
            return new SettingsJson(text, canEdit: false, hasComments, mistake, [.. entries], open);
        }

        int Characters(long offset) => Encoding.UTF8.GetCharCount(bytes.AsSpan(..(int)offset));
    }

    /// <summary>Returns the text with one key set to a JSON value. A new key goes after the last one, with the same indentation.</summary>
    public string Set(string name, string value)
    {
        if (Find(name) is { } entry)
        {
            return text[..entry.ValueStart] + value + text[entry.ValueEnd..];
        }

        string line = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        string key = JsonSerializer.Serialize(name) + ": " + value;
        if (Entries is [.., var last])
        {
            string before = text[..last.KeyStart];
            string gap = before[(before.TrimEnd().Length)..];
            return text[..last.ValueEnd] + "," + (gap.Contains('\n', StringComparison.Ordinal) ? line + gap[(gap.LastIndexOf('\n') + 1)..] : " ") + key + text[last.ValueEnd..];
        }

        string rest = text[Open..];
        return text[..Open] + line + "  " + key + (rest.StartsWith('}') ? line : string.Empty) + rest;
    }

    /// <summary>Returns the text without a key and without the comma that it no longer needs.</summary>
    public string Remove(string name)
    {
        if (Find(name) is not { } entry)
        {
            return text;
        }

        int index = Entries.IndexOf(entry);
        if (index + 1 < Entries.Length)
        {
            return text[..entry.KeyStart] + text[Entries[index + 1].KeyStart..];
        }

        int start = index > 0 ? Entries[index - 1].ValueEnd : Open;
        return text[..start] + text[entry.ValueEnd..];
    }

    /// <summary>The reader of the framework ignores the case of a key, and the last one wins.</summary>
    public JsonEntry? Find(string name) => Entries.LastOrDefault(entry => entry.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static JsonProblem? FindMistake(string text)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(text);
            return document.RootElement.ValueKind == JsonValueKind.Object ? null : new JsonProblem(1, 1);
        }
        catch (JsonException exception)
        {
            // The position counts bytes from 0. A column in characters needs the text of the line.
            int line = (int)exception.LineNumber.GetValueOrDefault();
            byte[] bytes = Encoding.UTF8.GetBytes(text.Split('\n')[line]);
            int offset = Math.Min((int)exception.BytePositionInLine.GetValueOrDefault(), bytes.Length);
            return new JsonProblem(line + 1, Encoding.UTF8.GetCharCount(bytes, 0, offset) + 1);
        }
    }
}
