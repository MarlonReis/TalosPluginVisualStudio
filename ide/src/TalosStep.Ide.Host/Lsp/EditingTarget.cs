using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using StreamJsonRpc;
using TalosStep.Ide.Engine.Editing;
using TalosStep.Ide.Engine.Editor;
using TalosStep.Ide.Engine.Features;
using TalosStep.Ide.Engine.Matching;
using TalosStep.Ide.Engine.Navigation;
using TalosStep.Ide.Engine.Results;
using TalosStep.Ide.Engine.Workspace;
using TalosStep.Ide.Host.Resources;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Host.Lsp;

/// <summary>Asks about one feature with its newest analysis. It refuses when the server is not running.</summary>
internal delegate Task<object?> FeatureQuery(
    string uri, Func<ProjectSnapshot, FeatureDocument, object?> answer, CancellationToken cancellationToken);

/// <summary>
/// Navigation from a step to its code, and the edits that the user can accept. An edit is never applied to a text that is not the one
/// that it was made for.
/// </summary>
internal sealed class EditingTarget(JsonRpc client, EditorSession session, IStepMatcher matcher, FeatureQuery query)
{
    public const string ApplyCommand = "talosStep.applyChange";

    /// <summary>From the protocol: the request is valid, but its result is not possible.</summary>
    internal const int RequestFailed = -32803;

    private const string QuickFix = "quickfix";
    private const int WarningMessage = 2;
    private const int InformationMessage = 3;

    private readonly HoverFinder definitions = new(matcher);
    private readonly UsageFinder usages = new(matcher, new NoCaseResults());
    private readonly StepGenerator generator = new(matcher);
    private readonly SentenceRenamer renamer = new(matcher);
    private readonly ProblemFinder problems = new(matcher, new CaseCatalog());
    private EditorTexts texts = EditorTexts.For(null);
    private bool hasActions;
    private bool hasDocumentChanges;
    private bool canCreateFiles;

    [JsonRpcMethod("textDocument/definition", UseSingleObjectParameterDeserialization = true)]
    public Task<Location[]?> DefinitionAsync(PositionParams parameters, CancellationToken cancellationToken) => AskAsync(
        parameters.TextDocument.Uri,
        (project, document) => DefinitionsAt(project, document, parameters.Position, cancellationToken).Select(item => LocationOf(item)).ToArray(),
        cancellationToken);

    [JsonRpcMethod("textDocument/references", UseSingleObjectParameterDeserialization = true)]
    public Task<Location[]?> ReferencesAsync(ReferenceParams parameters, CancellationToken cancellationToken) => AskAsync<Location[]>(
        parameters.TextDocument.Uri,
        (project, document) =>
        {
            DefinitionDetails[] found = DefinitionsAt(project, document, parameters.Position, cancellationToken);
            IEnumerable<Location> own = parameters.Context is { IncludeDeclaration: true } ? found.Select(item => LocationOf(item)) : [];
            return
            [
                .. own,
                .. usages.FindSteps(project, found.Select(item => item.Info.Position), cancellationToken)
                    .Select(place => new Location(DocumentUris.FromPath(place.Path), place.Range)),
            ];
        },
        cancellationToken);

    [JsonRpcMethod("textDocument/codeAction", UseSingleObjectParameterDeserialization = true)]
    public Task<object[]?> CodeActionAsync(CodeActionParams parameters, CancellationToken cancellationToken) => AskAsync(
        parameters.TextDocument.Uri,
        (project, document) =>
        {
            // The client can ask for one group of actions only.
            if (parameters.Context?.Only is { } only && !only.Contains(QuickFix))
            {
                return [];
            }

            int line = new EditorText(document.Text).Locate(parameters.Range.Start).Line;
            return Enum.GetValues<EditKind>()
                .Select(kind => (Kind: kind, Offer: Create(project, document, kind, line, cancellationToken)))
                .Where(item => item.Offer is not null)
                .Select(item => new Command(
                    item.Offer!.Title,
                    ApplyCommand,
                    [
                        new EditReference(
                            parameters.TextDocument.Uri, item.Kind, line, FileChange.StampOf(document.Text), item.Offer.Change.Path, item.Offer.Change.Stamp),
                    ]))
                .Select(command => hasActions ? new CodeAction(command.Title, QuickFix, command) : (object)command)
                .ToArray();
        },
        cancellationToken);

    [JsonRpcMethod("workspace/executeCommand", UseSingleObjectParameterDeserialization = true)]
    public async Task<object?> ExecuteCommandAsync(ExecuteCommandParams parameters, CancellationToken cancellationToken)
    {
        if (parameters is not { Command: ApplyCommand, Arguments: [var edit] })
        {
            throw new LocalRpcException("The command is not known.") { ErrorCode = (int)StreamJsonRpc.Protocol.JsonRpcErrorCode.InvalidParams };
        }

        // The change on disk may not have been seen yet.
        session.Refresh(edit.Target);
        Offer? offer = await AskAsync(
            edit.Uri,
            (project, document) => FileChange.StampOf(document.Text) == edit.FeatureStamp
                && Create(project, document, edit.Kind, edit.Line, cancellationToken) is { } current
                && current.Change.Stamp == edit.TargetStamp
                && string.Equals(current.Change.Path, edit.Target, StringComparison.OrdinalIgnoreCase)
                    ? current
                    : null,
            cancellationToken).ConfigureAwait(false);
        if (offer is null)
        {
            await ShowAsync(texts.Get("FileChanged")).ConfigureAwait(false);
            return null;
        }

        ApplyEditResult result = await client.InvokeWithParameterObjectAsync<ApplyEditResult>(
            "workspace/applyEdit", new ApplyEditParams(offer.Title, Convert([offer.Change])), cancellationToken).ConfigureAwait(false);
        if (!result.Applied)
        {
            await ShowAsync(texts.Get("NotApplied")).ConfigureAwait(false);
        }

        return null;
    }

    [JsonRpcMethod("textDocument/prepareRename", UseSingleObjectParameterDeserialization = true)]
    public async Task<TextRange?> PrepareRenameAsync(PositionParams parameters, CancellationToken cancellationToken)
    {
        (SentenceRename Rename, TextRange Range)? result = await RenameAsync(parameters.TextDocument.Uri, parameters.Position, null, cancellationToken)
            .ConfigureAwait(false);
        return result?.Range;
    }

    [JsonRpcMethod("textDocument/rename", UseSingleObjectParameterDeserialization = true)]
    public async Task<WorkspaceEdit?> RenameAsync(RenameParams parameters, CancellationToken cancellationToken)
    {
        string uri = parameters.TextDocument.Uri;
        if (await RenameAsync(uri, parameters.Position, parameters.NewName, cancellationToken).ConfigureAwait(false)
            is not { Rename.Files: { IsEmpty: false } files })
        {
            return null;
        }

        MessageAction? answer = await client.InvokeWithParameterObjectAsync<MessageAction?>(
            "window/showMessageRequest",
            new ShowMessageRequestParams(
                InformationMessage,
                texts.Get("ConfirmRename", string.Join('\n', files.Select(file => Path.GetFileName(file.Path)))),
                [new MessageAction(texts.Get("Rename")), new MessageAction(texts.Get("Cancel"))]),
            cancellationToken).ConfigureAwait(false);
        if (answer?.Title != texts.Get("Rename"))
        {
            return null;
        }

        // The user can take long to answer, and the files can change meanwhile.
        foreach (FileChange file in files)
        {
            session.Refresh(file.Path);
        }

        (SentenceRename Rename, TextRange Range)? now = await RenameAsync(uri, parameters.Position, parameters.NewName, cancellationToken)
            .ConfigureAwait(false);
        return now is { } current && current.Rename.Files.Select(file => (file.Path, file.Stamp)).SequenceEqual(files.Select(file => (file.Path, file.Stamp)))
            ? Convert(files)
            : throw new LocalRpcException(texts.Get("FileChanged")) { ErrorCode = RequestFailed };
    }

    /// <summary>Reads what the client can do.</summary>
    internal void Configure(InitializeParams parameters)
    {
        WorkspaceEditCapabilities? edits = parameters.Capabilities?.Workspace?.WorkspaceEdit;
        texts = EditorTexts.For(parameters.Locale);
        hasActions = parameters.Capabilities?.TextDocument?.CodeAction?.CodeActionLiteralSupport is not null;
        hasDocumentChanges = edits?.DocumentChanges == true;
        canCreateFiles = hasDocumentChanges && edits!.ResourceOperations?.Contains("create") == true;
    }

    private static Location LocationOf(DefinitionDetails definition) =>
        new(DocumentUris.FromPath(definition.Info.Position.Path), definition.NameRange);

    private DefinitionDetails[] DefinitionsAt(
        ProjectSnapshot project, FeatureDocument document, TextPosition position, CancellationToken cancellationToken) =>
        [.. definitions.Find(project, document, position, cancellationToken)?.Definitions ?? []];

    private async Task<T?> AskAsync<T>(string uri, Func<ProjectSnapshot, FeatureDocument, T?> answer, CancellationToken cancellationToken)
        where T : class => (T?)await query(uri, (project, document) => answer(project, document), cancellationToken).ConfigureAwait(false);

    /// <summary>Makes one edit, or returns null when it does not apply to the line.</summary>
    private Offer? Create(ProjectSnapshot project, FeatureDocument document, EditKind kind, int line, CancellationToken cancellationToken)
    {
        if (kind == EditKind.UseNextId)
        {
            EditorText text = new(document.Text);
            return problems.Find(project, document, cancellationToken)
                .Where(problem => problem.Code == ProblemCodes.CaseId && text.Locate(problem.Range.Start).Line == line)
                .Select(problem => CaseIdSuggester.Create(project, document, problem))
                .Select(found => found is { } next ? new Offer(texts.Get("UseNextId", next.Id), next.Change) : null)
                .FirstOrDefault();
        }

        DefinitionStyle style = kind == EditKind.GeneratePattern ? DefinitionStyle.Pattern : DefinitionStyle.Sentence;
        if (generator.Create(project, document, line + 1, style, cancellationToken) is not { } step)
        {
            return null;
        }

        StepGeneration result = kind == EditKind.GenerateAll ? generator.Create(project, document, null, style, cancellationToken)! : step;
        bool isNew = result.Change.Original is null;
        string file = Path.GetFileName(result.Change.Path);
        return (isNew && !canCreateFiles) || (kind == EditKind.GenerateAll && result.Count == step.Count) ? null
            : kind == EditKind.GenerateAll ? new Offer(texts.Get("GenerateAll", result.Count, file), result.Change)
            : new Offer(texts.Get(isNew ? kind + "InNewFile" : kind.ToString(), file), result.Change);
    }

    private async Task<(SentenceRename Rename, TextRange Range)?> RenameAsync(
        string uri, TextPosition position, string? newName, CancellationToken cancellationToken)
    {
        object? result = await query(
            uri,
            (project, document) =>
            {
                Hover? hover = definitions.Find(project, document, position, cancellationToken);
                SentenceRename rename = hover is null ? new SentenceRename(RenameRefusal.NotFound, [])
                    : hover.Definitions.Length > 1 ? new SentenceRename(RenameRefusal.Ambiguous, [])
                    : renamer.Rename(project, hover.Definitions[0].Info.Position, newName, cancellationToken);
                return (rename, hover?.Sentence ?? default);
            },
            cancellationToken).ConfigureAwait(false);
        return result is not ValueTuple<SentenceRename, TextRange> found ? null
            : found.Item1.Refusal == RenameRefusal.None ? found
            : throw new LocalRpcException(texts.Explain(found.Item1.Refusal)) { ErrorCode = RequestFailed };
    }

    private WorkspaceEdit Convert(IEnumerable<FileChange> files) => hasDocumentChanges
        ? new WorkspaceEdit(DocumentChanges: [.. files.SelectMany(ConvertFile)])
        : new WorkspaceEdit(files.ToDictionary(file => DocumentUris.FromPath(file.Path), file => EditsOf(file)));

    private IEnumerable<object> ConvertFile(FileChange file)
    {
        string uri = DocumentUris.FromPath(file.Path);
        if (file.Original is null)
        {
            yield return new CreateFile("create", uri);
        }

        yield return new DocumentEdit(new VersionedDocument(uri, session.VersionOf(uri)), EditsOf(file));
    }

    private static IReadOnlyList<TextEdit> EditsOf(FileChange file) => [.. file.Changes.Select(change => new TextEdit(change.Range, change.NewText))];

    private Task ShowAsync(string message) =>
        client.NotifyWithParameterObjectAsync("window/showMessage", new ShowMessageParams(WarningMessage, message));

    private sealed record Offer(string Title, FileChange Change);
}
