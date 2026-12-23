using System;
using System.Threading.Tasks;
using StreamJsonRpc;
using TalosStep.Ide.Engine;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Host;

/// <summary>What the methods of every helper process share: a handshake first, and errors with a code.</summary>
internal abstract class ApiTarget
{
    private volatile bool isInitialized;

    /// <summary>Accepts the version of the client. Other requests work from here on.</summary>
    protected InitializeResult Accept(Handshake handshake, InitializeRequest request)
    {
        try
        {
            InitializeResult result = handshake.Accept(request);
            isInitialized = true;
            return result;
        }
        catch (HandshakeException exception)
        {
            throw Translate(exception);
        }
    }

    protected async Task<T> RunAsync<T>(Func<Task<T>> action)
    {
        try
        {
            return isInitialized
                ? await action().ConfigureAwait(false)
                : throw new EngineException(ProtocolErrorCodes.NotInitialized, "The first request must be \"initialize\".");
        }
        catch (EngineException exception)
        {
            throw Translate(exception);
        }
    }

    private static LocalRpcException Translate(EngineException exception) =>
        new(exception.Message) { ErrorCode = exception.ErrorCode };
}
