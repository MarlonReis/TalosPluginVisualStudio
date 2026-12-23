namespace TalosStep.Ide.Protocol;

/// <summary>Answer to <see cref="InitializeRequest"/>.</summary>
public sealed class InitializeResult
{
    public required string ProtocolVersion { get; init; }

    public required string HostVersion { get; init; }

    public required string RuntimeVersion { get; init; }
}
