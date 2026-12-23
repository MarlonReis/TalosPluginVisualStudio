using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace TalosStep.VisualStudio.Evidence;

/// <summary>
/// Keeps copies of pictures for the window, because Remote UI only shows a picture that has a path. The folder belongs to the user, has a
/// limit and is empty after the window closes. A folder that a crash left behind goes away the next time.
/// </summary>
internal sealed class FrameStore : IDisposable
{
    private const string LockName = "in-use";

    /// <summary>100 MB.</summary>
    private const long DefaultLimit = 104_857_600;
    private readonly object gate = new();
    private readonly string root;
    private readonly long limit;
    private readonly LinkedList<(string Key, string Path, long Bytes)> files = new();
    private FileStream? owner;
    private string folder = string.Empty;

    public FrameStore()
        : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TalosStep", "frames"), DefaultLimit)
    {
    }

    internal FrameStore(string root, long limit) => (this.root, this.limit) = (root, limit);

    /// <summary>The path of a picture that is still here, or null.</summary>
    public string? Find(string key)
    {
        lock (gate)
        {
            for (LinkedListNode<(string Key, string Path, long Bytes)>? node = files.First; node is not null; node = node.Next)
            {
                if (node.Value.Key == key)
                {
                    files.Remove(node);
                    files.AddLast(node);
                    return node.Value.Path;
                }
            }

            return null;
        }
    }

    /// <summary>Writes a picture. The oldest ones go away when there are too many.</summary>
    public async Task<string> AddAsync(string key, byte[] png, CancellationToken cancellationToken)
    {
        string path;
        lock (gate)
        {
            Open();
            path = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".png");
        }

        await File.WriteAllBytesAsync(path, png, cancellationToken);
        lock (gate)
        {
            files.AddLast((key, path, png.Length));
            while (files.Count > 1 && files.Sum(file => file.Bytes) > limit)
            {
                TryDelete(files.First!.Value.Path);
                files.RemoveFirst();
            }
        }

        return path;
    }

    /// <summary>Deletes every picture.</summary>
    public void Clear()
    {
        lock (gate)
        {
            files.Clear();
            owner?.Dispose();
            owner = null;
            if (folder.Length > 0)
            {
                TryDeleteFolder(folder);
                folder = string.Empty;
            }
        }
    }

    public void Dispose() => Clear();

    private void Open()
    {
        if (owner is not null)
        {
            return;
        }

        foreach (string old in Directory.Exists(root) ? Directory.GetDirectories(root) : [])
        {
            // The other Visual Studio keeps this file open while it runs.
            if (TryDelete(Path.Combine(old, LockName)))
            {
                TryDeleteFolder(old);
            }
        }

        folder = Path.Combine(root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        owner = new FileStream(Path.Combine(folder, LockName), FileMode.CreateNew, FileAccess.Write, FileShare.None);
    }

    private static bool TryDelete(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void TryDeleteFolder(string path)
    {
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The window can still show a picture. The next start deletes the folder.
        }
    }
}
