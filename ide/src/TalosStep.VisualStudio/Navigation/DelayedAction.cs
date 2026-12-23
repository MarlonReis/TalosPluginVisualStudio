using System;
using System.Threading;
using System.Threading.Tasks;
using TalosStep.VisualStudio.Hosting;

namespace TalosStep.VisualStudio.Navigation;

/// <summary>Runs an action after a pause without new requests. A new request cancels the one in progress.</summary>
internal sealed class DelayedAction(Func<CancellationToken, Task> action, TimeSpan pause, IExtensionLog log) : IDisposable
{
    private readonly object gate = new();
    private CancellationTokenSource? current;
    private bool isDisposed;

    public void Request()
    {
        CancellationTokenSource source = new();
        lock (gate)
        {
            if (isDisposed)
            {
                return;
            }

            current?.Cancel();
            current = source;
        }

        _ = RunAsync(source);
    }

    public void Dispose()
    {
        lock (gate)
        {
            isDisposed = true;
            current?.Cancel();
            current = null;
        }
    }

    private async Task RunAsync(CancellationTokenSource source)
    {
        try
        {
            await Task.Delay(pause, source.Token).ConfigureAwait(false);
            await action(source.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // A newer request replaced this one.
        }
        catch (Exception exception)
        {
            // Last barrier of a background task. The type is enough for the log.
            log.Write($"The code information is not available: {exception.GetType().Name}.");
        }
        finally
        {
            lock (gate)
            {
                if (current == source)
                {
                    current = null;
                }

                source.Dispose();
            }
        }
    }
}
