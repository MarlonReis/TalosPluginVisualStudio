using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility.UI;

namespace TalosStep.VisualStudio.Shell;

/// <summary>
/// The commands of one screen. Only one of them runs at a time, so a second click while the first one works does nothing. A failure
/// becomes a message.
/// </summary>
internal sealed class ExclusiveCommand(IShell shell)
{
    private int isBusy;

    public AsyncCommand Create(Func<CancellationToken, Task> action) => new((_, cancellationToken) => RunAsync(action, cancellationToken));

    /// <summary>A command of a row. The parameter is the key of the row.</summary>
    public AsyncCommand Create(Func<string, CancellationToken, Task> action) =>
        new((parameter, cancellationToken) => RunAsync(token => action(parameter as string ?? string.Empty, token), cancellationToken));

    public async Task RunAsync(Func<CancellationToken, Task> action, CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref isBusy, 1) == 1)
        {
            return;
        }

        try
        {
            await action(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            await shell.ReportAsync(exception, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Volatile.Write(ref isBusy, 0);
        }
    }
}
