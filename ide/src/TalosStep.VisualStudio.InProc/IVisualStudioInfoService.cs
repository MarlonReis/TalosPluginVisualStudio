using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.ServiceHub.Framework;

namespace TalosStep.VisualStudio.InProc;

/// <summary>Brokered service that runs inside devenv.exe.</summary>
public interface IVisualStudioInfoService
{
    /// <summary>Returns the release version, such as "17.14.9", or null when the shell does not report it.</summary>
    Task<string?> GetVersionAsync(CancellationToken cancellationToken);

    /// <summary>Identity of the service, shared by both processes.</summary>
    public static class Configuration
    {
        public const string ServiceName = "TalosStep.VisualStudioInfoService";

        public static readonly Version ServiceVersion = new(1, 0);

        public static ServiceRpcDescriptor ServiceDescriptor => new ServiceJsonRpcDescriptor(
            new ServiceMoniker(ServiceName, ServiceVersion),
            ServiceJsonRpcDescriptor.Formatters.MessagePack,
            ServiceJsonRpcDescriptor.MessageDelimiters.BigEndianInt32LengthHeader);
    }
}
