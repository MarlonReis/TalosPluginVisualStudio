using System;

namespace TalosStep.VisualStudio.Hosting;

internal enum HostFailure
{
    /// <summary>No .NET 10 runtime was found.</summary>
    RuntimeMissing,

    /// <summary>The extension and the helper process use different protocol versions.</summary>
    IncompatibleProtocol,

    /// <summary>The helper process rejected the solution folder.</summary>
    Rejected,

    /// <summary>The helper process failed too many times and waits for a manual restart.</summary>
    RestartLimitReached,
}

/// <summary>The helper process cannot be used, and trying again right away does not help.</summary>
internal sealed class HostUnavailableException(HostFailure failure, string message, Exception? inner = null)
    : Exception(message, inner)
{
    public HostFailure Failure { get; } = failure;

    /// <summary>The code of the answer when the helper process refused a request, from <c>ProtocolErrorCodes</c>.</summary>
    public int? ErrorCode { get; init; }
}
