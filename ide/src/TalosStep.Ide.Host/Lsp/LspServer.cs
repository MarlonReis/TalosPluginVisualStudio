using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using StreamJsonRpc;
using TalosStep.Gherkin;
using TalosStep.Ide.Engine.Editor;
using TalosStep.Ide.Engine.Matching;
using TalosStep.Ide.Engine.Workspace;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Host.Lsp;

/// <summary>The language server for feature files. It translates messages and leaves the decisions to the engine.</summary>
internal sealed class LspServer
{
    /// <summary>From the protocol: a request arrived before "initialize".</summary>
    internal const int ServerNotInitialized = -32002;

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    /// <summary>The protocol has no kinds for Gherkin, so these only choose an icon. Scenarios use 6.</summary>
    private static readonly Dictionary<TokenKind, int> _symbolKinds = new()
    {
        [TokenKind.Feature] = 2,
        [TokenKind.Rule] = 3,
        [TokenKind.Background] = 9,
        [TokenKind.Examples] = 18,
    };

    private readonly LspConnection rpc;
    private readonly TaskCompletionSource exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly EditorSession session;
    private readonly HoverFinder hovers = new(new StepMatcher());
    private readonly EditingTarget editing;
    private State state;
    private bool hasSnippets;
    private bool hasSymbolTree;
    private bool hasMarkdownItems;
    private bool hasMarkdownHover;

    private LspServer(Stream input, Stream output, EditorSession session)
    {
        this.session = session;
        rpc = new LspConnection(new LspMessageHandler(output, input, new SystemTextJsonFormatter { JsonSerializerOptions = _json }));
        editing = new EditingTarget(rpc, session, new StepMatcher(), (uri, answer, cancellationToken) => AskAsync(uri, answer, cancellationToken));
        rpc.AddLocalRpcTarget(this);
        rpc.AddLocalRpcTarget(editing);
    }

    private enum State
    {
        Created,
        Running,
        ShutDown,
        Ended,
        Aborted,
    }

    /// <summary>Runs until the client sends "exit", closes the input or the token is canceled. Returns the exit code.</summary>
    public static async Task<int> RunAsync(
        Stream input, Stream output, TextWriter log, HostOptions options, TimeSpan pause, CancellationToken cancellationToken)
    {
        AnalysisWorkspace workspace = AnalysisWorkspace.CreateDefault();
        workspace.SetTrust(options.TrustedFolders);
        using EditorSession session = new(workspace, new StepMatcher(), FolderWatcher.Start, pause, log);
        LspServer server = new(input, output, session);
        using JsonRpc rpc = server.rpc;
        using CancellationTokenRegistration registration = cancellationToken.Register(() => server.exited.TrySetResult());
        rpc.StartListening();
        Task sending = server.SendDiagnosticsAsync();
        using CancellationTokenSource lifetime = new();
        Task receiving = options.PipeName.Length == 0 ? Task.CompletedTask : SourceChannel.RunAsync(options.PipeName, session, log, lifetime.Token);

        // The connection only completes when its last read ends, and a read of the standard input cannot be canceled. So "exit" does
        // not wait for it. WhenAny also ignores the failure of a lost connection, because it only means the end of the session.
        await Task.WhenAny(rpc.Completion, server.exited.Task).ConfigureAwait(false);
        session.Dispose();
        await lifetime.CancelAsync().ConfigureAwait(false);
        await receiving.ConfigureAwait(false);
        await Task.WhenAny(sending).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return server.state == State.Aborted ? ExitCodes.ExitWithoutShutdown : ExitCodes.Success;
    }

    [JsonRpcMethod("initialize", UseSingleObjectParameterDeserialization = true)]
    public object Initialize(InitializeParams parameters)
    {
        if (state != State.Created)
        {
            throw Refuse();
        }

        TextDocumentCapabilities? client = parameters.Capabilities?.TextDocument;
        hasSnippets = client?.Completion?.CompletionItem?.SnippetSupport == true;
        hasMarkdownItems = client?.Completion?.CompletionItem?.DocumentationFormat?.Contains(MarkupContent.Markdown) == true;
        hasMarkdownHover = client?.Hover?.ContentFormat?.Contains(MarkupContent.Markdown) == true;
        hasSymbolTree = client?.DocumentSymbol?.HierarchicalDocumentSymbolSupport == true;
        editing.Configure(parameters);
        state = State.Running;
        return new
        {
            capabilities = new
            {
                textDocumentSync = new { openClose = true, change = 1, save = new { includeText = false } },
                completionProvider = new { triggerCharacters = new[] { " ", "@", "|", "<" }, resolveProvider = true },
                hoverProvider = true,
                documentSymbolProvider = true,
                documentFormattingProvider = true,
                definitionProvider = true,
                referencesProvider = true,

                // An edit needs an answer from the client, so it is a command and not a part of the action.
                codeActionProvider = parameters.Capabilities?.Workspace?.ApplyEdit == true ? new { codeActionKinds = new[] { "quickfix" } } : null,
                executeCommandProvider = new { commands = new[] { EditingTarget.ApplyCommand } },
                renameProvider = new { prepareProvider = client?.Rename?.PrepareSupport == true },
            },
            serverInfo = new { name = "TalosStep", version = HostApplication.Version },
        };
    }

    [JsonRpcMethod("initialized", UseSingleObjectParameterDeserialization = true)]
    public void Initialized(JsonElement parameters)
    {
        // The notification carries nothing that this version needs.
    }

    [JsonRpcMethod("shutdown")]
    public object? Shutdown()
    {
        RequireRunning();
        state = State.ShutDown;
        session.Dispose();
        return null;
    }

    [JsonRpcMethod("exit")]
    public void Exit()
    {
        state = state == State.ShutDown ? State.Ended : State.Aborted;
        exited.TrySetResult();
    }

    // The library runs these four in the order in which they arrive, before it starts the next request.

    [JsonRpcMethod("textDocument/didOpen", UseSingleObjectParameterDeserialization = true)]
    public void DidOpen(DidOpenParams parameters)
    {
        if (state == State.Running)
        {
            session.Open(parameters.TextDocument.Uri, parameters.TextDocument.Version, parameters.TextDocument.Text);
        }
    }

    [JsonRpcMethod("textDocument/didChange", UseSingleObjectParameterDeserialization = true)]
    public void DidChange(DidChangeParams parameters)
    {
        if (state == State.Running && parameters.ContentChanges is [.., var last])
        {
            session.Change(parameters.TextDocument.Uri, parameters.TextDocument.Version ?? 0, last.Text);
        }
    }

    [JsonRpcMethod("textDocument/didSave", UseSingleObjectParameterDeserialization = true)]
    public void DidSave(TextDocumentParams parameters)
    {
        if (state == State.Running)
        {
            session.Save(parameters.TextDocument.Uri);
        }
    }

    [JsonRpcMethod("textDocument/didClose", UseSingleObjectParameterDeserialization = true)]
    public void DidClose(TextDocumentParams parameters)
    {
        if (state == State.Running)
        {
            session.Close(parameters.TextDocument.Uri);
        }
    }

    [JsonRpcMethod("textDocument/completion", UseSingleObjectParameterDeserialization = true)]
    public Task<CompletionList?> CompletionAsync(PositionParams parameters, CancellationToken cancellationToken)
    {
        string uri = parameters.TextDocument.Uri;
        return AskAsync(
            uri,
            (project, document) => new CompletionList(
                IsIncomplete: true,
                [
                    .. CompletionFinder.Find(project, document, parameters.Position, hasSnippets, cancellationToken)
                        .Select((item, index) => Convert(uri, item, index)),
                ]),
            cancellationToken);
    }

    [JsonRpcMethod("completionItem/resolve", UseSingleObjectParameterDeserialization = true)]
    public async Task<CompletionItem> ResolveAsync(CompletionItem item, CancellationToken cancellationToken)
    {
        RequireRunning();
        MarkupContent? documentation = item.Data is not { } data ? null : await AskAsync(
            data.Uri,
            (project, _) => DefinitionDetails.Find(project.Bindings, new SourcePosition(data.Path, data.Line, data.Column)) is { } definition
                ? Describe([definition], hasMarkdownItems)
                : null,
            cancellationToken).ConfigureAwait(false);
        return item with { Documentation = documentation };
    }

    [JsonRpcMethod("textDocument/hover", UseSingleObjectParameterDeserialization = true)]
    public Task<HoverResult?> HoverAsync(PositionParams parameters, CancellationToken cancellationToken) => AskAsync(
        parameters.TextDocument.Uri,
        (project, document) => hovers.Find(project, document, parameters.Position, cancellationToken) is { } hover
            ? new HoverResult(Describe(hover.Definitions, hasMarkdownHover), hover.Range)
            : null,
        cancellationToken);

    [JsonRpcMethod("textDocument/documentSymbol", UseSingleObjectParameterDeserialization = true)]
    public Task<object[]?> DocumentSymbolAsync(TextDocumentParams parameters, CancellationToken cancellationToken) => AskAsync(
        parameters.TextDocument.Uri,
        (_, document) => hasSymbolTree
            ? SymbolFinder.Find(document).Select(Convert).ToArray<object>()
            : [.. SymbolFinder.Find(document).SelectMany(symbol => Flatten(symbol, null, parameters.TextDocument.Uri))],
        cancellationToken);

    [JsonRpcMethod("textDocument/formatting", UseSingleObjectParameterDeserialization = true)]
    public Task<TextEdit[]?> FormattingAsync(TextDocumentParams parameters, CancellationToken cancellationToken)
    {
        RequireRunning();
        string? text = session.TextOf(parameters.TextDocument.Uri);
        return Task.Run(
            () => text is null ? null : TableFormatter.Format(text).Select(edit => new TextEdit(edit.Range, edit.NewText)).ToArray(),
            cancellationToken);
    }

    private static CompletionItem Convert(string uri, Completion item, int index) => new()
    {
        Label = item.Label,
        Kind = item.Kind switch
        {
            CompletionKind.Keyword => 14,
            CompletionKind.Step => 3,
            CompletionKind.Tag => 12,
            CompletionKind.TableHeader => 22,
            _ => 5,
        },
        Detail = item.Definition?.Summary,
        SortText = index.ToString("D4", System.Globalization.CultureInfo.InvariantCulture),

        // The search accepts any part of the sentence. Clients only compare the start, so they must see the typed text there.
        FilterText = item.Typed.Length > 0 ? item.Typed : item.Label,
        InsertTextFormat = item.IsSnippet ? 2 : 1,
        TextEdit = new TextEdit(item.Range, item.NewText),
        Data = item.Definition is { Info.Position: var position }
            ? new DefinitionReference(uri, position.Path, position.Line, position.Column)
            : null,
    };

    private static DocumentSymbol Convert(Symbol symbol) => new(
        symbol.Name, symbol.Keyword, KindOf(symbol), symbol.Range, symbol.Header, [.. symbol.Children.Select(child => Convert(child))]);

    private static IEnumerable<SymbolInformation> Flatten(Symbol symbol, string? container, string uri) => symbol.Children
        .SelectMany(child => Flatten(child, symbol.Name, uri))
        .Prepend(new SymbolInformation(symbol.Name, KindOf(symbol), new Location(uri, symbol.Range), container));

    private static int KindOf(Symbol symbol) => _symbolKinds.GetValueOrDefault(symbol.Kind, 6);

    private static MarkupContent Describe(IEnumerable<DefinitionDetails> definitions, bool useMarkdown) => new(
        useMarkdown ? MarkupContent.Markdown : MarkupContent.PlainText,
        string.Join("\n\n", definitions.Select(definition => definition.Describe(useMarkdown))));

    /// <summary>The analysis runs on another thread, so the server keeps reading messages, for example a cancellation.</summary>
    private Task<T?> AskAsync<T>(
        string uri,
        Func<ProjectSnapshot, Engine.Features.FeatureDocument, T?> answer,
        CancellationToken cancellationToken)
    {
        RequireRunning();
        return Task.Run(() => session.AskAsync(uri, answer, cancellationToken), cancellationToken);
    }

    private async Task SendDiagnosticsAsync()
    {
        await foreach (PublishDiagnosticsParams message in session.Outbox.ReadAllAsync().ConfigureAwait(false))
        {
            await rpc.NotifyWithParameterObjectAsync("textDocument/publishDiagnostics", message).ConfigureAwait(false);
        }
    }

    private void RequireRunning()
    {
        if (state != State.Running)
        {
            throw Refuse();
        }
    }

    private LocalRpcException Refuse() => state == State.Created
        ? new LocalRpcException("The first request must be \"initialize\".") { ErrorCode = ServerNotInitialized }
        : new LocalRpcException("The server does not accept this request now.") { ErrorCode = (int)StreamJsonRpc.Protocol.JsonRpcErrorCode.InvalidRequest };
}
