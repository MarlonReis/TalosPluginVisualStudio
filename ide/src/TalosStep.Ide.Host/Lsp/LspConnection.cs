using System;
using System.Text.Json;
using StreamJsonRpc;
using StreamJsonRpc.Protocol;

namespace TalosStep.Ide.Host.Lsp;

/// <summary>Answers failures with the codes of the protocol and without details, because an exception can carry text of the user.</summary>
internal sealed class LspConnection(IJsonRpcMessageHandler handler) : JsonRpc(handler)
{
    protected override JsonRpcError.ErrorDetail CreateErrorDetails(JsonRpcRequest request, Exception exception) => exception switch
    {
        LocalRpcException => base.CreateErrorDetails(request, exception),
        RpcArgumentDeserializationException or JsonException => new JsonRpcError.ErrorDetail
        {
            Code = JsonRpcErrorCode.InvalidParams,
            Message = "The parameters are not valid.",
        },
        _ => new JsonRpcError.ErrorDetail
        {
            Code = JsonRpcErrorCode.InternalError,
            Message = $"The request failed: {exception.GetType().Name}.",
        },
    };
}
