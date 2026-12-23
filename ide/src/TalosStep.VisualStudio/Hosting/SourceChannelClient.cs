using System;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using StreamJsonRpc;
using TalosStep.Ide.Protocol;
using TalosStep.VisualStudio.Navigation;

namespace TalosStep.VisualStudio.Hosting;

/// <summary>Named pipes to the helper processes.</summary>
internal static class HostPipe
{
    /// <summary>Short prefix: Unix limits the length of the socket path that backs a named pipe.</summary>
    public static string NewName() => "ts." + Convert.ToHexString(RandomNumberGenerator.GetBytes(16));

    public static NamedPipeClientStream Open(string name) => new(
        ".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
}

/// <summary>Sends the open documents to the language server, which Visual Studio tells only about feature files.</summary>
internal static class SourceChannelClient
{
    /// <summary>Runs until the server ends or the token is canceled.</summary>
    public static async Task RunAsync(string pipeName, OpenDocuments documents, CancellationToken cancellationToken)
    {
        using NamedPipeClientStream pipe = HostPipe.Open(pipeName);
        await pipe.ConnectAsync(cancellationToken).ConfigureAwait(false);
        using JsonRpc rpc = new(new HeaderDelimitedMessageHandler(pipe, pipe, new SystemTextJsonFormatter()));
        rpc.StartListening();

        // Many changes while one is on its way become one message.
        Channel<bool> signal = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
        void OnChanged() => signal.Writer.TryWrite(true);
        documents.Changed += OnChanged;
        try
        {
            int known = 0;
            while (!rpc.Completion.IsCompleted)
            {
                (int version, var changes) = documents.Since(known);
                if (changes.Count > 0)
                {
                    await rpc.InvokeWithCancellationAsync<bool>(
                        ProtocolInfo.ChangeDocumentsMethod, [new ChangeDocumentsRequest { Changes = changes }], cancellationToken).ConfigureAwait(false);
                    known = version;
                }

                Task<bool> next = signal.Reader.ReadAsync(cancellationToken).AsTask();
                await Task.WhenAny(next, rpc.Completion).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
            }
        }
        finally
        {
            documents.Changed -= OnChanged;
        }
    }
}
