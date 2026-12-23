using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Commands;
using Microsoft.VisualStudio.Extensibility.Shell;
using Microsoft.VisualStudio.Extensibility.ToolWindows;
using Microsoft.VisualStudio.Extensibility.UI;
using Microsoft.VisualStudio.RpcContracts.RemoteUI;
using TalosStep.VisualStudio.Evidence;
using TalosStep.VisualStudio.Resources;

namespace TalosStep.VisualStudio.Shell;

/// <summary>The window of the evidence, in the area of the documents.</summary>
[VisualStudioContribution]
internal sealed class EvidenceWindow : ToolWindow
{
    private readonly EvidenceModel model;

    /// <summary>Visual Studio creates it.</summary>
    public EvidenceWindow(EvidenceModel model)
    {
        this.model = model;
        Title = Strings.EvidenceTitle;
    }

    /// <inheritdoc/>
    public override ToolWindowConfiguration ToolWindowConfiguration => new() { Placement = ToolWindowPlacement.DocumentWell };

    /// <inheritdoc/>
    public override Task<IRemoteUserControl> GetContentAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IRemoteUserControl>(new EvidenceContent(model));

    /// <inheritdoc/>
    public override Task OnShowAsync(CancellationToken cancellationToken) => model.ResumeAsync(cancellationToken);

    /// <inheritdoc/>
    public override Task OnHideAsync(CancellationToken cancellationToken)
    {
        model.Hide();
        return Task.CompletedTask;
    }
}

/// <summary>Remote UI finds <c>EvidenceContent.xaml</c> by the name of this class.</summary>
internal sealed class EvidenceContent(EvidenceModel model) : RemoteUserControl(model);

/// <summary>Opens the window.</summary>
[VisualStudioContribution]
internal sealed class OpenEvidenceCommand : Command
{
    /// <inheritdoc/>
    public override CommandConfiguration CommandConfiguration => new("%TalosStep.OpenEvidence.DisplayName%")
    {
        Icon = new(ImageMoniker.KnownValues.Image, IconSettings.IconAndText),
    };

    /// <inheritdoc/>
    public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken) =>
        Extensibility.Shell().ShowToolWindowAsync<EvidenceWindow>(activate: true, cancellationToken);
}
