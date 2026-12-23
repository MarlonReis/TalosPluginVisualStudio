using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.ServiceHub.Framework;
using Microsoft.VisualStudio.Extensibility;
using TalosStep.VisualStudio.InProc;

namespace TalosStep.VisualStudio.Shell;

/// <summary>Asks the in-process component for the version, which the out-of-process API does not offer.</summary>
internal sealed class VisualStudioVersionReader(VisualStudioExtensibility extensibility)
{
    public async Task<string?> ReadAsync(CancellationToken cancellationToken)
    {
        IVisualStudioInfoService? service = await extensibility.ServiceBroker.GetProxyAsync<IVisualStudioInfoService>(
            IVisualStudioInfoService.Configuration.ServiceDescriptor, cancellationToken).ConfigureAwait(false);
        using (service as IDisposable)
        {
            return service is null ? null : await service.GetVersionAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
