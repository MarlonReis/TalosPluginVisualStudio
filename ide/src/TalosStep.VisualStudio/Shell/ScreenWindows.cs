using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Commands;
using Microsoft.VisualStudio.Extensibility.ToolWindows;
using Microsoft.VisualStudio.Extensibility.UI;
using Microsoft.VisualStudio.RpcContracts.RemoteUI;
using TalosStep.VisualStudio.Resources;
using TalosStep.VisualStudio.Screens;

namespace TalosStep.VisualStudio.Shell;

/// <summary>The window that shows the controls of an application.</summary>
[VisualStudioContribution]
internal sealed class InspectorWindow : ToolWindow
{
    private readonly InspectorModel model;

    /// <summary>Visual Studio creates it.</summary>
    public InspectorWindow(InspectorModel model)
    {
        this.model = model;
        Title = Strings.InspectorTitle;
    }

    /// <inheritdoc/>
    public override ToolWindowConfiguration ToolWindowConfiguration => new() { Placement = ToolWindowPlacement.DocumentWell, DockDirection = Dock.Right };

    /// <inheritdoc/>
    public override Task<IRemoteUserControl> GetContentAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IRemoteUserControl>(new InspectorContent(model));
}

/// <summary>Remote UI finds <c>InspectorContent.xaml</c> by the name of this class.</summary>
internal sealed class InspectorContent(InspectorModel model) : RemoteUserControl(model);

/// <summary>Opens the inspector.</summary>
[VisualStudioContribution]
internal sealed class OpenInspectorCommand(InspectorModel model, ShellActions shell) : Command
{
    /// <inheritdoc/>
    public override CommandConfiguration CommandConfiguration => new("%TalosStep.OpenInspector.DisplayName%")
    {
        Icon = new(ImageMoniker.KnownValues.FindSymbol, IconSettings.IconAndText),
    };

    /// <inheritdoc/>
    public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken) => new ExclusiveCommand(shell).RunAsync(
        async token =>
        {
            await Extensibility.Shell().ShowToolWindowAsync<InspectorWindow>(activate: true, token).ConfigureAwait(false);
            await model.OpenAsync(token).ConfigureAwait(false);
        },
        cancellationToken);
}

/// <summary>The window that records what a person does in an application.</summary>
[VisualStudioContribution]
internal sealed class RecorderWindow : ToolWindow
{
    private readonly RecorderModel model;

    /// <summary>Visual Studio creates it.</summary>
    public RecorderWindow(RecorderModel model)
    {
        this.model = model;
        Title = Strings.RecorderTitle;
    }

    /// <inheritdoc/>
    public override ToolWindowConfiguration ToolWindowConfiguration => new() { Placement = ToolWindowPlacement.DocumentWell, DockDirection = Dock.Right };

    /// <inheritdoc/>
    public override Task<IRemoteUserControl> GetContentAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IRemoteUserControl>(new RecorderContent(model));
}

/// <summary>Remote UI finds <c>RecorderContent.xaml</c> by the name of this class.</summary>
internal sealed class RecorderContent(RecorderModel model) : RemoteUserControl(model);

/// <summary>Opens the recorder.</summary>
[VisualStudioContribution]
internal sealed class OpenRecorderCommand(RecorderModel model, ShellActions shell) : Command
{
    /// <inheritdoc/>
    public override CommandConfiguration CommandConfiguration => new("%TalosStep.OpenRecorder.DisplayName%")
    {
        Icon = new(ImageMoniker.KnownValues.Record, IconSettings.IconAndText),
    };

    /// <inheritdoc/>
    public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken) => new ExclusiveCommand(shell).RunAsync(
        async token =>
        {
            await Extensibility.Shell().ShowToolWindowAsync<RecorderWindow>(activate: true, token).ConfigureAwait(false);
            await model.OpenAsync(token).ConfigureAwait(false);
        },
        cancellationToken);
}
