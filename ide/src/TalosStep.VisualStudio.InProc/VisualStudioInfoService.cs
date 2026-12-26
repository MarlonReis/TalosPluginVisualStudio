using System.Threading;
using System.Threading.Tasks;
using Microsoft.ServiceHub.Framework;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace TalosStep.VisualStudio.InProc;

[VisualStudioContribution]
internal sealed class VisualStudioInfoService : IVisualStudioInfoService
{
    [VisualStudioContribution]
    public static BrokeredServiceConfiguration BrokeredServiceConfiguration => new(
        IVisualStudioInfoService.Configuration.ServiceName,
        IVisualStudioInfoService.Configuration.ServiceVersion,
        typeof(VisualStudioInfoService))
    {
        // Visual Studio refuses the other process of the extension without Public.
        ServiceAudience = BrokeredServiceAudience.Local | BrokeredServiceAudience.Public,
    };

    /// <inheritdoc/>
    public async Task<string?> GetVersionAsync(CancellationToken cancellationToken)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        IVsShell? shell = await AsyncServiceProvider.GlobalProvider.GetServiceAsync(typeof(SVsShell)) as IVsShell;
        object? version = null;
        shell?.GetProperty((int)__VSSPROPID5.VSSPROPID_ReleaseVersion, out version);
        return version as string;
    }
}
