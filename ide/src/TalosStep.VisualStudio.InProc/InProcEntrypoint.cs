using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.Extensibility;

namespace TalosStep.VisualStudio.InProc;

[VisualStudioContribution]
internal sealed class InProcEntrypoint : Extension
{
    /// <inheritdoc/>
    public override ExtensionConfiguration ExtensionConfiguration => new()
    {
        RequiresInProcessHosting = true,
    };

    /// <inheritdoc/>
    protected override void InitializeServices(IServiceCollection serviceCollection)
    {
        serviceCollection.ProfferBrokeredService(
            VisualStudioInfoService.BrokeredServiceConfiguration,
            IVisualStudioInfoService.Configuration.ServiceDescriptor);
        serviceCollection.ProfferBrokeredService(RunBridge.BrokeredServiceConfiguration, IRunBridge.Configuration.ServiceDescriptor);
        serviceCollection.ProfferBrokeredService(PictureBridge.BrokeredServiceConfiguration, IPictureBridge.Configuration.ServiceDescriptor);
        base.InitializeServices(serviceCollection);
    }
}
