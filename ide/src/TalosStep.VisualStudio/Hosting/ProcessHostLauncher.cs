using System;
using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using TalosStep.Ide.Protocol;

namespace TalosStep.VisualStudio.Hosting;

/// <summary>Starts "dotnet TalosStep.Ide.Host.dll api" and connects to its named pipe.</summary>
internal sealed class ProcessHostLauncher(HostProgram program, TimeSpan startTimeout) : IHostLauncher
{
    public async Task<IHostSession> LaunchAsync(CancellationToken cancellationToken)
    {
        string pipeName = HostPipe.NewName();
        string[] arguments =
        [
            ProtocolInfo.ApiMode,
            ProtocolInfo.PipeOption, pipeName,
            ProtocolInfo.ParentProcessOption, Environment.ProcessId.ToString(CultureInfo.InvariantCulture),
        ];
        Process process = await program.StartAsync(arguments, usesStreams: false, cancellationToken).ConfigureAwait(false);
        NamedPipeClientStream pipe = HostPipe.Open(pipeName);
        ProcessHostSession? session = null;
        try
        {
            await ConnectAsync(process, pipe, cancellationToken).ConfigureAwait(false);
            session = new ProcessHostSession(process, pipe);
            return session;
        }
        finally
        {
            if (session is null)
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
                await ProcessHostSession.EndAsync(process, TimeSpan.Zero).ConfigureAwait(false);
            }
        }
    }

    private async Task ConnectAsync(Process process, NamedPipeClientStream pipe, CancellationToken cancellationToken)
    {
        using CancellationTokenSource attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        attempt.CancelAfter(startTimeout);
        Task connection = pipe.ConnectAsync(attempt.Token);
        Task exit = process.WaitForExitAsync(attempt.Token);
        Task first = await Task.WhenAny(connection, exit).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (first == connection && connection.IsCompletedSuccessfully)
        {
            return;
        }

        bool ended = exit.IsCompletedSuccessfully;
        await attempt.CancelAsync().ConfigureAwait(false);
        await Task.WhenAny(connection).ConfigureAwait(false);
        throw new HostStartException(ended
            ? $"it ended with code {process.ExitCode}."
            : "it did not open its pipe in time.");
    }
}
