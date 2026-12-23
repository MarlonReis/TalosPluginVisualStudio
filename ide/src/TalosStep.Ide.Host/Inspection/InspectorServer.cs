using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using StreamJsonRpc;
using TalosStep.Ide.Engine;

namespace TalosStep.Ide.Host.Inspection;

/// <summary>Serves the inspector over a named pipe. It also ends when an application hangs, because its thread cannot be stopped.</summary>
internal sealed class InspectorServer(
    Handshake handshake, IScreen screen, IScreenWorker worker, IVideoReader videos, IParentProcess parent, TimeSpan connectTimeout, TimeSpan callLimit, TextWriter log)
{
    /// <summary>Lets the answer with the error leave before the process ends.</summary>
    private static readonly TimeSpan _farewell = TimeSpan.FromMilliseconds(200);

    public Task<int> RunAsync(string pipeName, CancellationToken cancellationToken) =>
        new PipeServer(parent, connectTimeout, log).RunAsync(pipeName, ServeAsync, cancellationToken);

    private async Task<int> ServeAsync(Stream pipe, Task parentExit)
    {
        using InspectorSession session = new(screen, worker, callLimit);
        using JsonRpc rpc = new(new HeaderDelimitedMessageHandler(pipe, pipe, new SystemTextJsonFormatter()));
        rpc.AddLocalRpcTarget(new InspectorApi(handshake, session, videos));
        rpc.StartListening();
        Task first = await Task.WhenAny(rpc.Completion, parentExit, session.Stalled).ConfigureAwait(false);
        if (first != session.Stalled)
        {
            return ExitCodes.Success;
        }

        await Task.Delay(_farewell, CancellationToken.None).ConfigureAwait(false);
        return ExitCodes.Stalled;
    }
}
