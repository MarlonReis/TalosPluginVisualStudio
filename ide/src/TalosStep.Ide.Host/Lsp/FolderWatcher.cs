using System;
using System.IO;

namespace TalosStep.Ide.Host.Lsp;

/// <summary>Reports what changes below a folder. The client only tells about the files that it opened.</summary>
internal sealed class FolderWatcher : IDisposable
{
    private readonly FileSystemWatcher watcher;

    /// <param name="folder">The folder to watch, with everything below it.</param>
    /// <param name="changed">Receives the path, and true when something was created or deleted.</param>
    /// <param name="lost">Called when the system dropped changes, so nothing is certain any more.</param>
    public FolderWatcher(string folder, Action<string, bool> changed, Action lost)
    {
        watcher = new FileSystemWatcher(folder)
        {
            IncludeSubdirectories = true,
            InternalBufferSize = 64 * 1024,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
        };
        watcher.Changed += (_, change) => changed(change.FullPath, false);
        watcher.Created += (_, change) => changed(change.FullPath, true);
        watcher.Deleted += (_, change) => changed(change.FullPath, true);
        watcher.Renamed += (_, change) =>
        {
            changed(change.OldFullPath, true);
            changed(change.FullPath, true);
        };
        watcher.Error += (_, _) => lost();
        watcher.EnableRaisingEvents = true;
    }

    /// <summary>The form that <see cref="EditorSession"/> asks for.</summary>
    public static IDisposable Start(string folder, Action<string, bool> changed, Action lost) => new FolderWatcher(folder, changed, lost);

    public void Dispose() => watcher.Dispose();
}
