using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Commands;
using TalosStep.VisualStudio.About;

namespace TalosStep.VisualStudio.Shell;

[VisualStudioContribution]
internal sealed class AboutCommand(AboutService about, OutputLog log) : Command
{
    /// <inheritdoc/>
    public override CommandConfiguration CommandConfiguration => new("%TalosStep.About.DisplayName%")
    {
        Icon = new(ImageMoniker.KnownValues.StatusInformation, IconSettings.IconAndText),
    };

    /// <inheritdoc/>
    public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken) =>
        new AboutPrompt(Extensibility, about, log).ShowAsync(restart: false, cancellationToken);
}
