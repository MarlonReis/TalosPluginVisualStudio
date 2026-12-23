using System;
using System.IO;
using System.Resources;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.Extensibility;
using TalosStep.VisualStudio.About;
using TalosStep.VisualStudio.Activation;
using TalosStep.VisualStudio.Cases;
using TalosStep.VisualStudio.Configuration;
using TalosStep.VisualStudio.Evidence;
using TalosStep.VisualStudio.Hosting;
using TalosStep.VisualStudio.Navigation;
using TalosStep.VisualStudio.Live;
using TalosStep.VisualStudio.Resources;
using TalosStep.VisualStudio.Running;
using TalosStep.VisualStudio.Screens;

namespace TalosStep.VisualStudio.Shell;

[VisualStudioContribution]
internal sealed class ExtensionEntrypoint : Extension
{
    /// <inheritdoc/>
    /// <remarks>Without LoadedWhen, Visual Studio loads the extension when the user opens a TalosStep command.</remarks>
    public override ExtensionConfiguration ExtensionConfiguration => new()
    {
        // The VSIX manifest of TalosStep.VisualStudio.InProc replaces this metadata.
        Metadata = new(
            id: "TalosStep.VisualStudio.7d0a4c52-6f0e-4b52-9d59-0c6d1f7a3b11",
            version: this.ExtensionAssemblyVersion,
            publisherName: "TalosStep",
            displayName: "TalosStep",
            description: "Tools for TalosStep features and steps."),
    };

    /// <inheritdoc/>
    protected override ResourceManager? ResourceManager => Strings.Manager;

    /// <inheritdoc/>
    protected override void InitializeServices(IServiceCollection serviceCollection)
    {
        base.InitializeServices(serviceCollection);
        serviceCollection.AddSingleton<OutputLog>();
        serviceCollection.AddSingleton<IExtensionLog>(services => services.GetRequiredService<OutputLog>());
        serviceCollection.AddSingleton<IDotnetCommand>(_ => DotnetCommand.Installed());
        serviceCollection.AddSingleton(services => new HostProgram(
            services.GetRequiredService<IDotnetCommand>(), HelperPath("Host"), services.GetRequiredService<IExtensionLog>()));
        serviceCollection.AddSingleton<IHostLauncher>(services => new ProcessHostLauncher(
            services.GetRequiredService<HostProgram>(), TimeSpan.FromSeconds(15)));
        serviceCollection.AddSingleton<OpenDocuments>();
        serviceCollection.AddSingleton<EditorServer>();
        serviceCollection.AddSingleton<IHostConnection>(services => new HostConnection(
            services.GetRequiredService<IHostLauncher>(),
            new RestartBudget(TimeProvider.System),
            services.GetRequiredService<OpenDocuments>(),
            services.GetRequiredService<IExtensionLog>(),
            async token => (await EditorSettings.ReadAsync(services.GetRequiredService<VisualStudioExtensibility>(), token).ConfigureAwait(false)).TrustedFolders));
        serviceCollection.AddSingleton(services => new InspectorHost(new HostConnection(
                new ProcessHostLauncher(
                    new HostProgram(
                        services.GetRequiredService<IDotnetCommand>(),
                        HelperPath("Inspector"),
                        services.GetRequiredService<IExtensionLog>(),
                        DotnetRuntime.Desktop),
                    TimeSpan.FromSeconds(15)),
                new RestartBudget(TimeProvider.System),
                new OpenDocuments(),
                services.GetRequiredService<IExtensionLog>())));
        serviceCollection.AddSingleton<InspectorService>();
        serviceCollection.AddSingleton<LastCaret>();
        serviceCollection.AddSingleton<InspectorModel>();
        serviceCollection.AddSingleton<RecorderModel>();
        serviceCollection.AddSingleton<SolutionCloseWatcher>();
        serviceCollection.AddSingleton<ISolutionReader, SolutionReader>();
        serviceCollection.AddSingleton<VisualStudioVersionReader>();
        serviceCollection.AddSingleton(TimeProvider.System);
        serviceCollection.AddSingleton<NavigationService>();
        serviceCollection.AddSingleton<HostService>();
        serviceCollection.AddSingleton<ShellActions>();
        serviceCollection.AddSingleton<IShell>(services => services.GetRequiredService<ShellActions>());
        serviceCollection.AddSingleton<SettingsModel>();
        serviceCollection.AddSingleton<IRunOutput>(services => services.GetRequiredService<OutputLog>());
        serviceCollection.AddSingleton<IRunSupport, RunSupport>();
        serviceCollection.AddSingleton<RunCenter>();
        serviceCollection.AddSingleton<MarginLink>();
        serviceCollection.AddSingleton<CaseSource>();
        serviceCollection.AddSingleton<CasesModel>();
        serviceCollection.AddSingleton<FrameStore>();
        serviceCollection.AddSingleton<EvidenceService>();
        serviceCollection.AddSingleton<EvidenceModel>();
        serviceCollection.AddSingleton<LiveModel>();
        serviceCollection.AddSingleton<OpenSnapshots>();
        serviceCollection.AddSingleton<UsageBoard>();
        serviceCollection.AddSingleton<UsageListData>();
        serviceCollection.AddSingleton<DefinitionCommands>();
        serviceCollection.AddSingleton(services => new AboutService(
            services.GetRequiredService<IHostConnection>(),
            services.GetRequiredService<ISolutionReader>(),
            services.GetRequiredService<IDotnetCommand>(),
            services.GetRequiredService<VisualStudioVersionReader>().ReadAsync,
            this.ExtensionAssemblyVersion.ToString()));
    }

    /// <summary>The VSIX has this assembly in "OutOfProc" and the helper process in "Host".</summary>
    /// <summary>Each helper process has its own folder in the extension.</summary>
    private static string HelperPath(string name) => Path.GetFullPath(Path.Combine(
        Path.GetDirectoryName(typeof(ExtensionEntrypoint).Assembly.Location)!,
        "..",
        name,
        $"TalosStep.Ide.{name}.dll"));
}
