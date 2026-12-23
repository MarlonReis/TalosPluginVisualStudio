using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Commands;
using Microsoft.VisualStudio.Extensibility.ToolWindows;
using Microsoft.VisualStudio.Extensibility.UI;
using Microsoft.VisualStudio.RpcContracts.RemoteUI;
using TalosStep.VisualStudio.Live;
using TalosStep.VisualStudio.Resources;

namespace TalosStep.VisualStudio.Shell;

/// <summary>The panel that follows a run, at the bottom.</summary>
[VisualStudioContribution]
internal sealed class RunWindow : ToolWindow
{
    private readonly LiveModel model;

    /// <summary>Visual Studio creates it.</summary>
    public RunWindow(LiveModel model)
    {
        this.model = model;
        Title = Strings.RunTitle;
    }

    /// <inheritdoc/>
    public override ToolWindowConfiguration ToolWindowConfiguration => new()
    {
        Placement = ToolWindowPlacement.DocumentWell,
        DockDirection = Dock.Bottom,
    };

    /// <inheritdoc/>
    public override Task<IRemoteUserControl> GetContentAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IRemoteUserControl>(new RunContent(model));
}

/// <summary>Remote UI finds <c>RunContent.xaml</c> by the name of this class.</summary>
internal sealed class RunContent(LiveModel model) : RemoteUserControl(model);

/// <summary>Opens the panel.</summary>
[VisualStudioContribution]
internal sealed class OpenRunCommand : Command
{
    /// <inheritdoc/>
    public override CommandConfiguration CommandConfiguration => new("%TalosStep.OpenRun.DisplayName%")
    {
        Icon = new(ImageMoniker.KnownValues.RunTest, IconSettings.IconAndText),
    };

    /// <inheritdoc/>
    public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken) =>
        Extensibility.Shell().ShowToolWindowAsync<RunWindow>(activate: true, cancellationToken);
}
