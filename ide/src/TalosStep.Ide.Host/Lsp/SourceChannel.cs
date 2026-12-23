using System;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using StreamJsonRpc;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Host.Lsp;

/// <summary>
/// Receives the C# files that are open in the editor. Visual Studio sends only feature files to this server, so without them an edit would
/// not know the changes that the user did not save.
/// </summary>
internal sealed class SourceChannel(EditorSession session)
{
    /// <summary>Serves one client until it leaves.</summary>
    public static async Task RunAsync(string pipeName, EditorSession session, TextWriter log, CancellationToken cancellationToken)
    {
        try
        {
            await using NamedPipeServerStream pipe = Pipes.Create(pipeName);
            await pipe.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
            using JsonRpc rpc = new(new HeaderDelimitedMessageHandler(pipe, pipe, new SystemTextJsonFormatter()));
            rpc.AddLocalRpcTarget(new SourceChannel(session));
            rpc.StartListening();
            await rpc.Completion.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            // Without the channel, the files on disk are used.
            await log.WriteLineAsync($"The source channel ended: {exception.GetType().Name}.").ConfigureAwait(false);
        }
    }

    [JsonRpcMethod(ProtocolInfo.ChangeDocumentsMethod)]
    public bool Change(ChangeDocumentsRequest request)
    {
        session.ChangeSources(request.Changes);
        return true;
    }
}
