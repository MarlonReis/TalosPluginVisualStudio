using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.ServiceHub.Framework;
using Microsoft.VisualStudio.Extensibility;
using TalosStep.Ide.Protocol;
using TalosStep.VisualStudio.InProc;
using TalosStep.VisualStudio.Running;

namespace TalosStep.VisualStudio.Shell;

/// <summary>
/// Sends the icons to the margin and receives the clicks. The margin lives in devenv.exe, because the out-of-process API does not offer it.
/// Without that component the feature still has its lenses.
/// </summary>
internal sealed class MarginLink(VisualStudioExtensibility extensibility, RunCenter runs, ShellActions shell, OutputLog log) : IDisposable
{
    private readonly CancellationTokenSource disposal = new();
    private int isListening;

    public async Task ShowAsync(string path, IReadOnlyList<ScenarioState> scenarios, CancellationToken cancellationToken)
    {
        try
        {
            IRunBridge? bridge = await extensibility.ServiceBroker.GetProxyAsync<IRunBridge>(
                IRunBridge.Configuration.ServiceDescriptor, cancellationToken).ConfigureAwait(false);
            using (bridge as IDisposable)
            {
                if (bridge is null)
                {
                    return;
                }

                await bridge.SetMarksAsync(path, ScenarioStates.MarksOf(scenarios), cancellationToken).ConfigureAwait(false);
            }

            if (Interlocked.Exchange(ref isListening, 1) == 0)
            {
                _ = ListenAsync();
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            log.Write($"The margin is not available: {exception.GetType().Name}.");
        }
    }

    public void Dispose()
    {
        disposal.Cancel();
        disposal.Dispose();
    }

    private async Task ListenAsync()
    {
        CancellationToken token = disposal.Token;
        try
        {
            IRunBridge? bridge = await extensibility.ServiceBroker.GetProxyAsync<IRunBridge>(
                IRunBridge.Configuration.ServiceDescriptor, token).ConfigureAwait(false);
            using (bridge as IDisposable)
            {
                while (bridge is not null)
                {
                    RunClick click = await bridge.WaitForClickAsync(token).ConfigureAwait(false);
                    _ = new ExclusiveCommand(shell).RunAsync(
                        cancellationToken => runs.StartAsync(new RunRequest { FeaturePath = click.Path, Line = click.Line }, cancellationToken), token);
                }
            }
        }
        catch (Exception exception)
        {
            // Last barrier of a background task. The next change in a feature listens again.
            log.Write($"The margin does not answer: {exception.GetType().Name}.");
        }
        finally
        {
            Volatile.Write(ref isListening, 0);
        }
    }
}
