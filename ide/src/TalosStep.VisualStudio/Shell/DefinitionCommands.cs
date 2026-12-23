using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Editor;
using Microsoft.VisualStudio.Extensibility.Shell;
using Microsoft.VisualStudio.RpcContracts.OpenDocument;
using TalosStep.Ide.Protocol;
using TalosStep.VisualStudio.About;
using TalosStep.VisualStudio.Hosting;
using TalosStep.VisualStudio.Navigation;
using TalosStep.VisualStudio.Resources;

namespace TalosStep.VisualStudio.Shell;

/// <summary>What the user can do from a step definition in C#.</summary>
internal sealed class DefinitionCommands(
    VisualStudioExtensibility extensibility,
    NavigationService navigation,
    OpenDocuments documents,
    UsageListData list,
    IShell shell)
{
    /// <summary>Shows the steps that use the definitions at the caret.</summary>
    public Task FindUsagesAsync(IClientContext context, CancellationToken cancellationToken) =>
        RunAsync(context, (usages, found) => ShowAsync(found, usages.IsPartial, cancellationToken), cancellationToken);

    /// <summary>Opens the only step, or the list when there are more.</summary>
    public Task GoToGherkinAsync(IClientContext context, CancellationToken cancellationToken) => RunAsync(
        context,
        (usages, found) => UsageQuery.StepsOf(found) switch
        {
            [] => shell.TellAsync(Strings.NotUsed, cancellationToken),
            [var step] => OpenAsync(step, cancellationToken),
            _ => ShowAsync(found, usages.IsPartial, cancellationToken),
        },
        cancellationToken);

    /// <summary>Changes the sentence of the definition and of the steps that use it.</summary>
    public Task RenameAsync(IClientContext context, CancellationToken cancellationToken) => RunAsync(
        context,
        (_, found) => found is [var definition]
            ? RenameAsync(definition.Definition, cancellationToken)
            : shell.TellAsync(Strings.OneDefinitionToRename, cancellationToken),
        cancellationToken);

    public async Task ShowAsync(IReadOnlyList<DefinitionUsages> definitions, bool isPartial, CancellationToken cancellationToken)
    {
        list.Show(UsageNode.Create(definitions), isPartial, OpenAsync);
        await extensibility.Shell().ShowToolWindowAsync<UsageWindow>(activate: true, cancellationToken).ConfigureAwait(false);
    }

    private async Task OpenAsync(SourcePosition position, CancellationToken cancellationToken)
    {
        // The editor counts lines and columns from 0.
        Microsoft.VisualStudio.RpcContracts.Utilities.Range place = new(position.Line - 1, position.Column - 1, position.Line - 1, position.Column - 1);
        await extensibility.Documents().OpenDocumentAsync(
            new Uri(position.Path), new OpenDocumentOptions(selection: place, ensureVisible: place, isPreview: true, activate: true), cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task RunAsync(
        IClientContext context, Func<UsageListResult, IReadOnlyList<DefinitionUsages>, Task> action, CancellationToken cancellationToken)
    {
        try
        {
            using ITextViewSnapshot? view = await extensibility.Editor().GetActiveTextViewAsync(context, cancellationToken).ConfigureAwait(false);
            if (view is null)
            {
                return;
            }

            string path = view.Document.Uri.LocalPath;
            documents.Update(path, view.Document.Text.CopyToString());
            if (await navigation.ListUsagesAsync(path, cancellationToken).ConfigureAwait(false) is not { } usages)
            {
                await shell.TellAsync(Strings.NoTalosStep, cancellationToken).ConfigureAwait(false);
                return;
            }

            ITextDocumentSnapshotLine line = view.Selection.ActivePosition.GetContainingLine();
            IReadOnlyList<DefinitionUsages> found = UsageQuery.At(
                usages, line.LineNumber + 1, view.Selection.ActivePosition.Offset - line.Text.Start.Offset + 1);
            await (found.Count == 0 ? shell.TellAsync(Strings.NoDefinition, cancellationToken) : action(usages, found)).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Last barrier: a failure becomes a message with an action.
            await shell.ReportAsync(exception, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task RenameAsync(DefinitionInfo definition, CancellationToken cancellationToken)
    {
        if (definition.Text is not { } old)
        {
            await shell.TellAsync(UsageText.Explain(RenameRefusal.NotLiteral), cancellationToken).ConfigureAwait(false);
            return;
        }

        string? text = await extensibility.Shell().ShowPromptAsync(
            UsageText.Format(Strings.RenamePrompt, old),
            new InputPromptOptions { DefaultText = old, Title = Strings.RenameTitle },
            cancellationToken).ConfigureAwait(false);
        if (text is null || text == old)
        {
            return;
        }

        RenameSentenceResult? result = await navigation.RenameAsync(definition.Position, old, text, cancellationToken).ConfigureAwait(false);
        if (result is null || result.Refusal != RenameRefusal.None)
        {
            await shell.TellAsync(result is null ? Strings.NoTalosStep : UsageText.Explain(result.Refusal), cancellationToken).ConfigureAwait(false);
            return;
        }

        string files = string.Join(Environment.NewLine, result.Files.Select(file => Path.GetFileName(file.Path)));
        if (await shell.AskAsync($"{Strings.ConfirmRename}{Environment.NewLine}{files}", Strings.RenameAction, Strings.CancelAction, cancellationToken)
            .ConfigureAwait(false))
        {
            await shell.ApplyAsync(result.Files, cancellationToken).ConfigureAwait(false);
        }
    }
}
