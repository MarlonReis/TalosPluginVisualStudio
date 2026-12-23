namespace TalosStep.Ide.Engine;

/// <summary>The extension and the helper process cannot work together.</summary>
public sealed class HandshakeException(int errorCode, string message) : EngineException(errorCode, message);
