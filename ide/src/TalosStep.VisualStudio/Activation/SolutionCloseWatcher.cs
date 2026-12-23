using System;
using System.Threading;
using System.Threading.Tasks;
using TalosStep.VisualStudio.Hosting;

namespace TalosStep.VisualStudio.Activation;

/// <summary>Ends the helper process when its solution closes or another one opens.</summary>
internal sealed class SolutionCloseWatcher(IHostConnection host, InspectorHost? inspector = null)
{
    private string? current;
    private int changes;

    /// <summary>Grows each time that the solution closes or another one opens.</summary>
    public int Changes => Volatile.Read(ref changes);

    /// <summary>Records the solution that the helper process is about to serve.</summary>
    public void Track(string? path) => current = path;

    /// <summary>Visual Studio also reports changes inside the same solution, which keep the process.</summary>
    public Task OnSolutionChangedAsync(string? path)
    {
        if (current is null || string.Equals(path, current, StringComparison.OrdinalIgnoreCase))
        {
            return Task.CompletedTask;
        }

        current = null;
        Interlocked.Increment(ref changes);
        return Task.WhenAll(host.StopAsync(), inspector?.Connection.StopAsync() ?? Task.CompletedTask);
    }
}
