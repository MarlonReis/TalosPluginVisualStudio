using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Commands;
using Microsoft.VisualStudio.Extensibility.ToolWindows;
using Microsoft.VisualStudio.Extensibility.UI;
using Microsoft.VisualStudio.ProjectSystem.Query;
using Microsoft.VisualStudio.RpcContracts.Notifications;
using Microsoft.VisualStudio.RpcContracts.RemoteUI;
using TalosStep.VisualStudio.Configuration;
using TalosStep.VisualStudio.Creation;
using TalosStep.VisualStudio.Hosting;
using TalosStep.VisualStudio.Resources;

namespace TalosStep.VisualStudio.Shell;

/// <summary>Opens the dialog that creates a test project.</summary>
[VisualStudioContribution]
internal sealed class NewProjectCommand(HostService host, ShellActions shell) : Command
{
    /// <inheritdoc/>
    public override CommandConfiguration CommandConfiguration => new("%TalosStep.NewProject.DisplayName%")
    {
        Icon = new(ImageMoniker.KnownValues.NewDocumentCollection, IconSettings.IconAndText),
    };

    /// <inheritdoc/>
    public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken) =>
        new ExclusiveCommand(shell).RunAsync(ShowAsync, cancellationToken);

    private async Task ShowAsync(CancellationToken cancellationToken)
    {
        // Ending this token closes the dialog. The dialog itself only has a Cancel button.
        using CancellationTokenSource open = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        NewProjectModel model = new(host, shell, open.Cancel);
        await model.PrepareAsync(cancellationToken).ConfigureAwait(false);
        using NewProjectContent content = new(model);
        try
        {
            await Extensibility.Shell().ShowDialogAsync(
                content, Strings.NewProjectTitle, new DialogOption(DialogButton.Close, DialogResult.Close), open.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // The project was created.
        }
    }
}

/// <summary>Remote UI finds <c>NewProjectContent.xaml</c> by the name of this class.</summary>
internal sealed class NewProjectContent(NewProjectModel model) : RemoteUserControl(model);

/// <summary>Opens the settings of a project of the solution.</summary>
[VisualStudioContribution]
internal sealed class SettingsCommand(SettingsModel model, ShellActions shell) : Command
{
    /// <inheritdoc/>
    public override CommandConfiguration CommandConfiguration => new("%TalosStep.OpenSettings.DisplayName%")
    {
        Icon = new(ImageMoniker.KnownValues.Settings, IconSettings.IconAndText),
    };

    /// <inheritdoc/>
    public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken) =>
        new ExclusiveCommand(shell).RunAsync(OpenAsync, cancellationToken);

    private async Task OpenAsync(CancellationToken cancellationToken)
    {
        IQueryResults<IProjectSnapshot> projects = await Extensibility.Workspaces()
            .QueryProjectsAsync(query => query.With(project => project.Path), cancellationToken).ConfigureAwait(false);
        IReadOnlyList<string> files = SettingsFinder.Find(projects.Select(project => project.Path).OfType<string>(), File.Exists);
        string? file = files.Count > 1
            ? await shell.ChooseAsync(Strings.SettingsPick, files, cancellationToken).ConfigureAwait(false)
            : files.FirstOrDefault();
        if (file is not null)
        {
            await Extensibility.Shell().ShowToolWindowAsync<SettingsWindow>(activate: true, cancellationToken).ConfigureAwait(false);
            await model.OpenAsync(file, cancellationToken).ConfigureAwait(false);
        }
        else if (files.Count == 0)
        {
            await shell.TellAsync(Strings.SettingsNoFile, cancellationToken).ConfigureAwait(false);
        }
    }
}

/// <summary>Opens the settings file that is selected in Solution Explorer.</summary>
[VisualStudioContribution]
internal sealed class FileSettingsCommand(SettingsModel model, ShellActions shell) : Command
{
    /// <inheritdoc/>
    public override CommandConfiguration CommandConfiguration => new("%TalosStep.OpenFileSettings.DisplayName%")
    {
        Icon = new(ImageMoniker.KnownValues.Settings, IconSettings.IconAndText),

        // guidSHLMainMenu and 521: the context menu of a file in Solution Explorer, as in the samples of VisualStudio.Extensibility.
        Placements = [CommandPlacement.VsctParent(new Guid("d309f791-903f-11d0-9efc-00a0c911004f"), id: 521, priority: 0x0100)],
        VisibleWhen = ActivationConstraint.ClientContext(ClientContextKey.Shell.ActiveSelectionFileName, @"^talosstep\.json$"),
    };

    /// <inheritdoc/>
    public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken) =>
        new ExclusiveCommand(shell).RunAsync(
            async token =>
            {
                Uri file = await context.GetSelectedPathAsync(token).ConfigureAwait(false);
                await Extensibility.Shell().ShowToolWindowAsync<SettingsWindow>(activate: true, token).ConfigureAwait(false);
                await model.OpenAsync(file.LocalPath, token).ConfigureAwait(false);
            },
            cancellationToken);
}

/// <summary>The settings editor, in the area of the documents.</summary>
[VisualStudioContribution]
internal sealed class SettingsWindow : ToolWindow
{
    private readonly SettingsModel model;

    /// <summary>Visual Studio creates it.</summary>
    public SettingsWindow(SettingsModel model)
    {
        this.model = model;
        Title = Strings.SettingsTitle;
    }

    /// <inheritdoc/>
    public override ToolWindowConfiguration ToolWindowConfiguration => new() { Placement = ToolWindowPlacement.DocumentWell };

    /// <inheritdoc/>
    public override Task<IRemoteUserControl> GetContentAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IRemoteUserControl>(new SettingsContent(model));
}

/// <summary>Remote UI finds <c>SettingsContent.xaml</c> by the name of this class.</summary>
internal sealed class SettingsContent(SettingsModel model) : RemoteUserControl(model);
