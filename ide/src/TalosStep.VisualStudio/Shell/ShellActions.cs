using System;
using System.Diagnostics;
using System.IO;
using System.ComponentModel;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.ServiceHub.Framework;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Editor;
using Microsoft.VisualStudio.Extensibility.Shell;
using Microsoft.VisualStudio.Extensibility.Shell.FileDialog;
using Microsoft.VisualStudio.ProjectSystem.Query;
using Microsoft.VisualStudio.RpcContracts.OpenDocument;
using TalosStep.Ide.Protocol;
using TalosStep.VisualStudio.About;
using TalosStep.VisualStudio.Activation;
using TalosStep.VisualStudio.Hosting;
using TalosStep.VisualStudio.InProc;
using TalosStep.VisualStudio.Resources;

namespace TalosStep.VisualStudio.Shell;

/// <inheritdoc/>
internal sealed class ShellActions(VisualStudioExtensibility extensibility, EditorServer editor, AboutService about, OutputLog log) : IShell
{
    public Task TellAsync(string message, CancellationToken cancellationToken) =>
        extensibility.Shell().ShowPromptAsync(message, PromptOptions.OK, cancellationToken);

    public Task<bool> AskAsync(string message, string yes, string no, CancellationToken cancellationToken) => extensibility.Shell().ShowPromptAsync(
        message, new PromptOptions<bool> { Choices = { { yes, true }, { no, false } }, DismissedReturns = false }, cancellationToken);

    public async Task<string?> ChooseAsync(string message, IReadOnlyList<string> choices, CancellationToken cancellationToken)
    {
        PromptOptions<int> options = new() { DismissedReturns = -1 };
        for (int index = 0; index < choices.Count; index++)
        {
            options.Choices.Add(choices[index], index);
        }

        int chosen = await extensibility.Shell().ShowPromptAsync(message, options, cancellationToken).ConfigureAwait(false);
        return chosen < 0 ? null : choices[chosen];
    }

    public Task<string?> PickProgramAsync(CancellationToken cancellationToken) => extensibility.Shell().ShowOpenFileDialogAsync(
        new FileDialogOptions { Title = Strings.PickApplication, Filters = new DialogFilters(new DialogFilter(Strings.Programs, "*.exe")) }, cancellationToken);

    public Task<string?> PickFolderAsync(CancellationToken cancellationToken) =>
        extensibility.Shell().ShowOpenFolderDialogAsync(new FolderDialogOptions { Title = Strings.PickFolder }, cancellationToken);

    public async Task OpenAsync(string path, int line, int column, CancellationToken cancellationToken) =>
        await extensibility.Documents().OpenDocumentAsync(
            new Uri(path),
            new OpenDocumentOptions(
                selection: new Microsoft.VisualStudio.RpcContracts.Utilities.Range(line - 1, column - 1, line - 1, column - 1), ensureVisible: null, isPreview: false, activate: true),
            cancellationToken).ConfigureAwait(false);

    public async Task<ProjectAddition> AddProjectAsync(string projectFile, CancellationToken cancellationToken)
    {
        WorkspacesExtensibility workspaces = extensibility.Workspaces();
        IQueryResults<ISolutionSnapshot> solutions = await workspaces
            .QuerySolutionAsync(solution => solution.With(item => item.Path), cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrEmpty(solutions.FirstOrDefault()?.Path))
        {
            return ProjectAddition.NoSolution;
        }

        try
        {
            await workspaces.UpdateSolutionAsync(
                solution => solution.With(item => item.Path), solution => solution.AddProject(projectFile), cancellationToken).ConfigureAwait(false);
            return ProjectAddition.Added;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            log.Write($"The project was not added: {exception.GetType().Name}.");
            return ProjectAddition.Failed;
        }
    }

    public async Task<IReadOnlyList<string>> ListTestProjectsAsync(CancellationToken cancellationToken)
    {
        IQueryResults<IProjectSnapshot> projects = await extensibility.Workspaces().QueryProjectsAsync(
            query => query
                .With(project => project.Path)
                .With(project => project.ProjectReferences.With(reference => reference.ReferencedProjectPath))
                .With(project => project.ActiveConfigurations
                    .With(configuration => configuration.PackageReferences.With(package => package.Name))),
            cancellationToken).ConfigureAwait(false);
        return
        [
            .. projects.Where(project => project.ProjectReferences.Select(reference => reference.ReferencedProjectPath).OfType<string>()
                    .Concat(project.ActiveConfigurations.SelectMany(configuration => configuration.PackageReferences).Select(package => package.Name))
                    .Any(SolutionInfo.IsTalosStep))
                .Select(project => project.Path).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase),
        ];
    }

    public async Task ReportAsync(Exception exception, CancellationToken cancellationToken)
    {
        // The type is enough for the log. A message can hold data of the user.
        log.Write($"The operation failed: {exception.GetType().Name}.");
        if (await AskAsync(Strings.UnexpectedError, Strings.RestartAction, Strings.CloseAction, cancellationToken).ConfigureAwait(false))
        {
            editor.RequestRestart();
            await new AboutPrompt(extensibility, about, log).ShowAsync(restart: true, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc/>
    public async Task<bool> ApplyAsync(IReadOnlyList<FileEditInfo> files, CancellationToken cancellationToken)
    {
        List<(ITextDocumentSnapshot Document, FileEditInfo File)> open = [];
        foreach (FileEditInfo file in files)
        {
            ITextDocumentSnapshot document = await extensibility.Documents()
                .OpenTextDocumentAsync(new Uri(file.Path), cancellationToken).ConfigureAwait(false);
            open.Add((document, file));
        }

        // The user can take long to answer, and the files can change meanwhile.
        if (open.Any(item => item.Document.Text.CopyToString() != item.File.OriginalText))
        {
            await TellAsync(Strings.FileChanged, cancellationToken).ConfigureAwait(false);
            return false;
        }

        EditResponse response = await extensibility.Editor().EditAsync(
            batch =>
            {
                foreach ((ITextDocumentSnapshot document, FileEditInfo file) in open)
                {
                    ITextDocumentEditor changes = document.AsEditable(batch);
                    foreach (TextEditInfo edit in file.Edits)
                    {
                        int start = document.Lines[edit.Line - 1].Text.Start.Offset + edit.Column - 1;
                        int end = document.Lines[edit.EndLine - 1].Text.Start.Offset + edit.EndColumn - 1;
                        changes.Replace(new TextRange(document, start, end - start), edit.NewText);
                    }
                }
            },
            cancellationToken).ConfigureAwait(false);
        if (!response.Succeeded)
        {
            await TellAsync(Strings.NotEdited, cancellationToken).ConfigureAwait(false);
        }

        return response.Succeeded;
    }

    /// <inheritdoc/>
    public Task ShowEvidenceAsync(CancellationToken cancellationToken) =>
        extensibility.Shell().ShowToolWindowAsync<EvidenceWindow>(activate: true, cancellationToken);

    /// <inheritdoc/>
    public async Task OpenExternalAsync(string path, CancellationToken cancellationToken)
    {
        // Only a folder and the one file name of the framework. Another file could be a program.
        if (!Directory.Exists(path) && !Path.GetFileName(path).Equals("recording.mp4", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Only a folder or a recording can be opened.", nameof(path));
        }

        try
        {
            using Process? opened = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception exception) when (exception is Win32Exception or FileNotFoundException)
        {
            log.Write($"Windows did not open the evidence: {exception.GetType().Name}.");
            await TellAsync(Strings.EvidenceMissing, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc/>
    public async Task CopyAsync(string text, CancellationToken cancellationToken)
    {
        IPictureBridge? bridge = await extensibility.ServiceBroker.GetProxyAsync<IPictureBridge>(
            IPictureBridge.Configuration.ServiceDescriptor, cancellationToken).ConfigureAwait(false);
        using (bridge as IDisposable)
        {
            if (bridge is null || !await bridge.CopyTextAsync(text, cancellationToken).ConfigureAwait(false))
            {
                await TellAsync(Strings.CopyFailed, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <inheritdoc/>
    public async Task ShowPictureAsync(string title, string description, byte[] png, CancellationToken cancellationToken)
    {
        IPictureBridge? bridge = await extensibility.ServiceBroker.GetProxyAsync<IPictureBridge>(
            IPictureBridge.Configuration.ServiceDescriptor, cancellationToken).ConfigureAwait(false);
        using (bridge as IDisposable)
        {
            if (bridge is null)
            {
                await TellAsync(Strings.PictureUnavailable, cancellationToken).ConfigureAwait(false);
                return;
            }

            await bridge.ShowAsync(title, description, png, cancellationToken).ConfigureAwait(false);
        }
    }
}
