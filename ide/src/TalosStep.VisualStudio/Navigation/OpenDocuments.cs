using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TalosStep.Ide.Protocol;

namespace TalosStep.VisualStudio.Navigation;

/// <summary>
/// The text of the feature and C# files that are open in the editor. The helper processes read the disk, so they need the changes that the
/// user did not save.
/// </summary>
internal sealed class OpenDocuments
{
    private readonly object gate = new();
    private readonly Dictionary<string, Entry> entries = new(StringComparer.OrdinalIgnoreCase);
    private int version;

    /// <summary>Raised after a text changed.</summary>
    public event Action? Changed;

    /// <summary>One file can have many views.</summary>
    public void Open(string path, string text) => Set(path, text, views: 1);

    /// <summary>Records the newest text. A file that was open before the extension started has no other notice.</summary>
    public void Update(string path, string text) => Set(path, text, views: 0);

    /// <summary>Returns true when the last view of the file closed.</summary>
    public bool Close(string path)
    {
        lock (gate)
        {
            if (!entries.TryGetValue(path, out Entry? entry) || entry.Text is null)
            {
                return false;
            }

            if (entry.Views > 1)
            {
                entries[path] = entry with { Views = entry.Views - 1 };
                return false;
            }

            // The file on disk counts again.
            entries[path] = new Entry(++version, null, 0);
        }

        Changed?.Invoke();
        return true;
    }

    /// <summary>Returns what changed after a version, and the version that the caller has then.</summary>
    public (int Version, IReadOnlyList<DocumentChange> Changes) Since(int known)
    {
        lock (gate)
        {
            return (version,
            [
                .. entries.Where(item => item.Value.Version > known)
                    .OrderBy(item => item.Value.Version)
                    .Select(item => new DocumentChange { Path = item.Key, Version = item.Value.Version, Text = item.Value.Text }),
            ]);
        }
    }

    private void Set(string path, string text, int views)
    {
        if (Path.GetExtension(path).ToUpperInvariant() is not (".CS" or ".FEATURE"))
        {
            return;
        }

        lock (gate)
        {
            Entry? entry = entries.GetValueOrDefault(path);
            int count = Math.Max((entry?.Views ?? 0) + views, 1);
            if (entry?.Text == text)
            {
                entries[path] = entry with { Views = count };
                return;
            }

            entries[path] = new Entry(++version, text, count);
        }

        Changed?.Invoke();
    }

    private sealed record Entry(int Version, string? Text, int Views);
}
