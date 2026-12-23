using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Commands;
using Microsoft.VisualStudio.Extensibility.Editor;
using Microsoft.VisualStudio.Extensibility.ToolWindows;
using Microsoft.VisualStudio.Extensibility.UI;
using Microsoft.VisualStudio.RpcContracts.RemoteUI;
using TalosStep.Ide.Protocol;
using TalosStep.VisualStudio.Cases;
using TalosStep.VisualStudio.Resources;
using TalosStep.VisualStudio.Running;

namespace TalosStep.VisualStudio.Shell;

/// <summary>The panel with the cases, on the left side.</summary>
[VisualStudioContribution]
internal sealed class CasesWindow : ToolWindow
{
    private readonly CasesModel model;

    /// <summary>Visual Studio creates it.</summary>
    public CasesWindow(CasesModel model)
    {
        this.model = model;
        Title = Strings.CasesTitle;
    }

    /// <inheritdoc/>
    public override ToolWindowConfiguration ToolWindowConfiguration => new()
    {
        Placement = ToolWindowPlacement.DocumentWell,
        DockDirection = Dock.Left,
    };

    /// <inheritdoc/>
    public override Task<IRemoteUserControl> GetContentAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IRemoteUserControl>(new CasesContent(model));

    /// <inheritdoc/>
    public override Task OnShowAsync(CancellationToken cancellationToken)
    {
        model.SetVisible(true);
        return base.OnShowAsync(cancellationToken);
    }

    /// <inheritdoc/>
    public override Task OnHideAsync(CancellationToken cancellationToken)
    {
        model.SetVisible(false);
        return base.OnHideAsync(cancellationToken);
    }
}

/// <summary>Remote UI finds <c>CasesContent.xaml</c> by the name of this class.</summary>
internal sealed class CasesContent(CasesModel model) : RemoteUserControl(model);

/// <summary>Opens the panel.</summary>
[VisualStudioContribution]
internal sealed class OpenCasesCommand : Command
{
    /// <inheritdoc/>
    public override CommandConfiguration CommandConfiguration => new("%TalosStep.OpenCases.DisplayName%")
    {
        Icon = new(ImageMoniker.KnownValues.TestGroup, IconSettings.IconAndText),
    };

    /// <inheritdoc/>
    public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken) =>
        Extensibility.Shell().ShowToolWindowAsync<CasesWindow>(activate: true, cancellationToken);
}

/// <summary>Runs every case of the solution.</summary>
[VisualStudioContribution]
internal sealed class RunAllCommand(CaseSource cases, ShellActions shell) : Command
{
    /// <inheritdoc/>
    public override CommandConfiguration CommandConfiguration => new("%TalosStep.RunAll.DisplayName%")
    {
        Icon = new(ImageMoniker.KnownValues.RunAll, IconSettings.IconAndText),
    };

    /// <inheritdoc/>
    public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken) =>
        new ExclusiveCommand(shell).RunAsync(cases.RunAllAsync, cancellationToken);
}

/// <summary>Runs the cases whose last result is a failure.</summary>
[VisualStudioContribution]
internal sealed class RunFailedCommand(CaseSource cases, ShellActions shell) : Command
{
    /// <inheritdoc/>
    public override CommandConfiguration CommandConfiguration => new("%TalosStep.RunFailed.DisplayName%")
    {
        Icon = new(ImageMoniker.KnownValues.RunFailedTest, IconSettings.IconAndText),
    };

    /// <inheritdoc/>
    public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken) =>
        new ExclusiveCommand(shell).RunAsync(cases.RunFailedAsync, cancellationToken);
}

/// <summary>Stops the run and the ones in the queue.</summary>
[VisualStudioContribution]
internal sealed class StopRunCommand(RunCenter runs, ShellActions shell) : Command
{
    /// <inheritdoc/>
    public override CommandConfiguration CommandConfiguration => new("%TalosStep.StopRun.DisplayName%")
    {
        Icon = new(ImageMoniker.KnownValues.Stop, IconSettings.IconAndText),
    };

    /// <inheritdoc/>
    public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken) =>
        new ExclusiveCommand(shell).RunAsync(runs.StopAsync, cancellationToken);
}

/// <summary>Runs or debugs the scenario at the caret of a feature.</summary>
internal abstract class CaretCommand(RunCenter runs, ShellActions shell, bool isDebug) : Command
{
    /// <inheritdoc/>
    public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken) => new ExclusiveCommand(shell).RunAsync(
        async token =>
        {
            RunRequest? request = null;
            using (ITextViewSnapshot? view = await Extensibility.Editor().GetActiveTextViewAsync(context, token).ConfigureAwait(false))
            {
                if (view is not null)
                {
                    int line = view.Document.GetLineNumberFromPosition(view.Selection.ActivePosition.Offset) + 1;
                    request = new RunRequest { FeaturePath = view.Document.Uri.LocalPath, Line = line, IsDebug = isDebug };
                }
            }

            if (request is not null)
            {
                await runs.StartAsync(request, token).ConfigureAwait(false);
            }
        },
        cancellationToken);
}

/// <inheritdoc cref="CaretCommand"/>
[VisualStudioContribution]
internal sealed class RunHereCommand(RunCenter runs, ShellActions shell) : CaretCommand(runs, shell, isDebug: false)
{
    /// <inheritdoc/>
    public override CommandConfiguration CommandConfiguration => new("%TalosStep.RunHere.DisplayName%")
    {
        Icon = new(ImageMoniker.KnownValues.Run, IconSettings.IconAndText),
        Placements = [CommandPlacement.VsctParent(new Guid("d309f791-903f-11d0-9efc-00a0c911004f"), id: 0x02B1, priority: 0x0110)],
        VisibleWhen = ActivationConstraint.ClientContext(ClientContextKey.Shell.ActiveEditorFileName, @"\.feature$"),
    };
}

/// <inheritdoc cref="CaretCommand"/>
[VisualStudioContribution]
internal sealed class DebugHereCommand(RunCenter runs, ShellActions shell) : CaretCommand(runs, shell, isDebug: true)
{
    /// <inheritdoc/>
    public override CommandConfiguration CommandConfiguration => new("%TalosStep.DebugHere.DisplayName%")
    {
        Icon = new(ImageMoniker.KnownValues.DebugSelection, IconSettings.IconAndText),
        Placements = [CommandPlacement.VsctParent(new Guid("d309f791-903f-11d0-9efc-00a0c911004f"), id: 0x02B1, priority: 0x0111)],
        VisibleWhen = ActivationConstraint.ClientContext(ClientContextKey.Shell.ActiveEditorFileName, @"\.feature$"),
    };
}

/// <summary>Runs every case of the feature that is selected in Solution Explorer.</summary>
[VisualStudioContribution]
internal sealed class RunFileCommand(RunCenter runs, ShellActions shell) : Command
{
    /// <inheritdoc/>
    public override CommandConfiguration CommandConfiguration => new("%TalosStep.RunFile.DisplayName%")
    {
        Icon = new(ImageMoniker.KnownValues.Run, IconSettings.IconAndText),
        Placements = [CommandPlacement.VsctParent(new Guid("d309f791-903f-11d0-9efc-00a0c911004f"), id: 521, priority: 0x0110)],
        VisibleWhen = ActivationConstraint.ClientContext(ClientContextKey.Shell.ActiveSelectionFileName, @"\.feature$"),
    };

    /// <inheritdoc/>
    public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken) => new ExclusiveCommand(shell).RunAsync(
        async token =>
        {
            Uri file = await context.GetSelectedPathAsync(token).ConfigureAwait(false);
            await runs.StartAsync(new RunRequest { FeaturePath = file.LocalPath }, token).ConfigureAwait(false);
        },
        cancellationToken);
}
