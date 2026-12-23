using System;
using System.IO;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine;

/// <summary>Validates the first message of a session.</summary>
public sealed class Handshake(string hostVersion, string runtimeVersion)
{
    public InitializeResult Accept(InitializeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.ProtocolVersion != ProtocolInfo.Version)
        {
            throw new HandshakeException(
                ProtocolErrorCodes.IncompatibleVersion,
                $"The extension uses protocol version {request.ProtocolVersion}, but this helper process supports version {ProtocolInfo.Version}. Reinstall the TalosStep extension.");
        }

        // The path is data that came from the IDE, so the message does not repeat it.
        if (!Path.IsPathFullyQualified(request.SolutionFolder) || !Directory.Exists(request.SolutionFolder))
        {
            throw new HandshakeException(
                ProtocolErrorCodes.InvalidSolutionFolder,
                "The solution folder must be an absolute path to an existing folder.");
        }

        return new InitializeResult
        {
            ProtocolVersion = ProtocolInfo.Version,
            HostVersion = hostVersion,
            RuntimeVersion = runtimeVersion,
        };
    }
}
