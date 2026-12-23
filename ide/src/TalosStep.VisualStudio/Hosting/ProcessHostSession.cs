using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using StreamJsonRpc;
using TalosStep.Ide.Protocol;

namespace TalosStep.VisualStudio.Hosting;

/// <summary>Session over JSON-RPC with a process that this extension started.</summary>
internal sealed class ProcessHostSession : IHostSession
{
    private static readonly TimeSpan ExitTimeout = TimeSpan.FromSeconds(2);

    /// <summary>More than the helper process gives to a run that it stops.</summary>
    private static readonly TimeSpan RunExitTimeout = TimeSpan.FromSeconds(60);

    private readonly Process process;
    private readonly JsonRpc rpc;
    private int disposed;
    private volatile bool mayHaveRuns;

    public ProcessHostSession(Process process, Stream stream)
    {
        this.process = process;
        rpc = new JsonRpc(new HeaderDelimitedMessageHandler(stream, stream, new SystemTextJsonFormatter()));
        rpc.StartListening();
    }

    public int ProcessId => process.Id;

    public bool IsAlive => !rpc.Completion.IsCompleted && !process.HasExited;

    public async Task<InitializeResult> InitializeAsync(InitializeRequest request, CancellationToken cancellationToken)
    {
        try
        {
            return await rpc.InvokeWithCancellationAsync<InitializeResult>(
                ProtocolInfo.InitializeMethod, [request], cancellationToken).ConfigureAwait(false);
        }
        catch (RemoteInvocationException exception)
        {
            HostFailure failure = exception.ErrorCode == ProtocolErrorCodes.IncompatibleVersion
                ? HostFailure.IncompatibleProtocol
                : HostFailure.Rejected;
            throw new HostUnavailableException(failure, exception.Message, exception);
        }
        catch (ConnectionLostException exception)
        {
            throw new HostStartException("it ended before it answered.", exception);
        }
    }

    public async Task<T> InvokeAsync<T>(string method, object request, CancellationToken cancellationToken)
    {
        mayHaveRuns |= method == ProtocolInfo.StartRunMethod;
        try
        {
            return await rpc.InvokeWithCancellationAsync<T>(method, [request], cancellationToken).ConfigureAwait(false);
        }
        catch (RemoteInvocationException exception)
        {
            throw new HostUnavailableException(HostFailure.Rejected, exception.Message, exception) { ErrorCode = exception.ErrorCode };
        }
        catch (Exception exception) when (exception is ConnectionLostException or ObjectDisposedException)
        {
            throw new HostStartException("it ended before it answered.", exception);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        // The helper process ends by itself when the pipe closes.
        rpc.Dispose();
        if (mayHaveRuns && !await WaitAsync(process, ExitTimeout).ConfigureAwait(false))
        {
            // It is stopping a run and cleaning up after the application. Ending it now could leave that application open.
            _ = EndAsync(process, RunExitTimeout);
            return;
        }

        await EndAsync(process, ExitTimeout).ConfigureAwait(false);
    }

    /// <summary>Waits for the process and ends it when it takes too long. The handle guarantees it is ours.</summary>
    internal static async Task EndAsync(Process process, TimeSpan timeout)
    {
        using (process)
        {
            if (!await WaitAsync(process, timeout).ConfigureAwait(false))
            {
                process.Kill();
                await process.WaitForExitAsync().ConfigureAwait(false);
            }
        }
    }

    private static async Task<bool> WaitAsync(Process process, TimeSpan timeout)
    {
        using CancellationTokenSource limit = new(timeout);
        try
        {
            await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
}
