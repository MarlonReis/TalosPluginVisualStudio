using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Commands;
using TalosStep.VisualStudio.About;
using TalosStep.VisualStudio.Hosting;

namespace TalosStep.VisualStudio.Shell;

[VisualStudioContribution]
internal sealed class RestartCommand(AboutService about, EditorServer editor, OutputLog log) : Command
{
    /// <inheritdoc/>
    public override CommandConfiguration CommandConfiguration => new("%TalosStep.Restart.DisplayName%")
    {
        Icon = new(ImageMoniker.KnownValues.Restart, IconSettings.IconAndText),
    };

    /// <inheritdoc/>
    public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
    {
        editor.RequestRestart();
        return new AboutPrompt(Extensibility, about, log).ShowAsync(restart: true, cancellationToken);
    }
}
