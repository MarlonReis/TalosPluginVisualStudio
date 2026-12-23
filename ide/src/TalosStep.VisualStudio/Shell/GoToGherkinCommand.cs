using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Commands;

namespace TalosStep.VisualStudio.Shell;

[VisualStudioContribution]
internal sealed class GoToGherkinCommand(DefinitionCommands commands) : Command
{
    /// <inheritdoc/>
    public override CommandConfiguration CommandConfiguration => new("%TalosStep.GoToGherkin.DisplayName%")
    {
        Icon = new(ImageMoniker.KnownValues.GoToReference, IconSettings.IconAndText),

        // guidSHLMainMenu and IDG_VS_CODEWIN_NAVIGATETOLOCATION, from vsshlids.h: the "Go To" group of the context menu of the editor.
        Placements = [CommandPlacement.VsctParent(new Guid("d309f791-903f-11d0-9efc-00a0c911004f"), id: 0x02B1, priority: 0x0101)],
        VisibleWhen = ActivationConstraint.EditorContentType("CSharp"),
    };

    /// <inheritdoc/>
    public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken) =>
        commands.GoToGherkinAsync(context, cancellationToken);
}
