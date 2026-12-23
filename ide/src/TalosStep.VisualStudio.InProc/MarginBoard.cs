using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Threading;

namespace TalosStep.VisualStudio.InProc;

/// <summary>Connects the icons in the margin with the service. Both live in devenv.exe but nothing else joins them.</summary>
internal static class MarginBoard
{
    private static readonly ConcurrentDictionary<string, IReadOnlyList<RunMark>> _marks = new(StringComparer.OrdinalIgnoreCase);
    private static readonly AsyncQueue<RunClick> _clicks = new();

    /// <summary>Raised with the path of a file whose icons changed. It can come from any thread.</summary>
    public static event Action<string>? Changed;

    public static IReadOnlyList<RunMark> Find(string path) => _marks.TryGetValue(path, out IReadOnlyList<RunMark>? found) ? found : [];

    public static void Set(string path, IReadOnlyList<RunMark> marks)
    {
        _marks[path] = marks;
        Changed?.Invoke(path);
    }

    public static void Click(string path, int line) => _clicks.Enqueue(new RunClick { Path = path, Line = line });

    public static Task<RunClick> WaitForClickAsync(CancellationToken cancellationToken) => _clicks.DequeueAsync(cancellationToken);
}
