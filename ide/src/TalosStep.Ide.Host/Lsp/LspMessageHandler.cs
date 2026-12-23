using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using StreamJsonRpc;
using StreamJsonRpc.Protocol;

namespace TalosStep.Ide.Host.Lsp;

/// <summary>
/// Answers a message that is not valid JSON-RPC and reads the next one. The base class would end the session, and the user would lose
/// the editor because of one bad message.
/// </summary>
internal sealed class LspMessageHandler(Stream output, Stream input, IJsonRpcMessageFormatter formatter)
    : HeaderDelimitedMessageHandler(output, input, formatter)
{
    protected override async ValueTask<JsonRpcMessage?> ReadCoreAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            try
            {
                return await base.ReadCoreAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (JsonException)
            {
                // The base class already skipped the bytes of the message.
                await WriteAsync(
                    new JsonRpcError
                    {
                        RequestId = RequestId.Null,
                        Error = new JsonRpcError.ErrorDetail
                        {
                            Code = JsonRpcErrorCode.ParseError,
                            Message = "The message is not valid JSON-RPC.",
                        },
                    },
                    cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
