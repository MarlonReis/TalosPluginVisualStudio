using System;

namespace TalosStep.Ide.Engine;

/// <summary>A failure that the client can understand and show.</summary>
public class EngineException(int errorCode, string message) : Exception(message)
{
    /// <summary>One of <see cref="Protocol.ProtocolErrorCodes"/>.</summary>
    public int ErrorCode { get; } = errorCode;
}
