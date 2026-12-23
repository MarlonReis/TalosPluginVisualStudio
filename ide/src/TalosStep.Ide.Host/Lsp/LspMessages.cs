using System.Collections.Generic;
using System.Text.Json;
using TalosStep.Ide.Engine.Editor;

namespace TalosStep.Ide.Host.Lsp;

// The parts of the Language Server Protocol 3.17 that this server uses. JSON names use camel case.
// Positions count UTF-16 units, which is the default of the protocol.

internal sealed record InitializeParams(ClientCapabilities? Capabilities = null, string? Locale = null);

internal sealed record ClientCapabilities(TextDocumentCapabilities? TextDocument = null, WorkspaceCapabilities? Workspace = null);

internal sealed record TextDocumentCapabilities(
    CompletionCapabilities? Completion = null,
    HoverCapabilities? Hover = null,
    DocumentSymbolCapabilities? DocumentSymbol = null,
    CodeActionCapabilities? CodeAction = null,
    RenameCapabilities? Rename = null);

internal sealed record CompletionCapabilities(CompletionItemCapabilities? CompletionItem = null);

internal sealed record CompletionItemCapabilities(bool SnippetSupport = false, IReadOnlyList<string>? DocumentationFormat = null);

internal sealed record HoverCapabilities(IReadOnlyList<string>? ContentFormat = null);

internal sealed record DocumentSymbolCapabilities(bool HierarchicalDocumentSymbolSupport = false);

internal sealed record TextDocumentIdentifier(string Uri, int? Version = null);

internal sealed record TextDocumentItem(string Uri, int Version, string Text);

internal sealed record DidOpenParams(TextDocumentItem TextDocument);

/// <summary>The server asks for the full text, so a change has no range.</summary>
internal sealed record ContentChange(string Text);

internal sealed record DidChangeParams(TextDocumentIdentifier TextDocument, IReadOnlyList<ContentChange> ContentChanges);

internal sealed record TextDocumentParams(TextDocumentIdentifier TextDocument);

internal sealed record PositionParams(TextDocumentIdentifier TextDocument, TextPosition Position);

internal sealed record TextEdit(TextRange Range, string NewText);

internal sealed record MarkupContent(string Kind, string Value)
{
    public const string Markdown = "markdown";
    public const string PlainText = "plaintext";
}

internal sealed record CompletionList(bool IsIncomplete, IReadOnlyList<CompletionItem> Items);

internal sealed record CompletionItem
{
    public required string Label { get; init; }

    public int? Kind { get; init; }

    public string? Detail { get; init; }

    public MarkupContent? Documentation { get; init; }

    public string? SortText { get; init; }

    public string? FilterText { get; init; }

    public int? InsertTextFormat { get; init; }

    public TextEdit? TextEdit { get; init; }

    /// <summary>What <c>completionItem/resolve</c> needs to find the definition again.</summary>
    public DefinitionReference? Data { get; init; }

    /// <summary>Fields of the client that this server does not know. They go back unchanged.</summary>
    [System.Text.Json.Serialization.JsonExtensionData]
    public Dictionary<string, JsonElement>? Others { get; init; }
}

/// <param name="Uri">The feature that asked.</param>
/// <param name="Path">The C# file.</param>
/// <param name="Line">Starts at 1.</param>
/// <param name="Column">Starts at 1.</param>
internal sealed record DefinitionReference(string Uri, string Path, int Line, int Column);

internal sealed record HoverResult(MarkupContent Contents, TextRange Range);

internal sealed record DocumentSymbol(
    string Name, string Detail, int Kind, TextRange Range, TextRange SelectionRange, IReadOnlyList<DocumentSymbol> Children);

internal sealed record SymbolInformation(string Name, int Kind, Location Location, string? ContainerName);

internal sealed record Location(string Uri, TextRange Range);

internal sealed record Diagnostic(
    TextRange Range, int Severity, string Code, string Source, string Message, IReadOnlyList<RelatedInformation> RelatedInformation);

internal sealed record RelatedInformation(Location Location, string Message);

/// <param name="Uri">The file.</param>
/// <param name="Version">The version of the text, or null for a file that the client did not open.</param>
/// <param name="Diagnostics">All problems of the file. An empty list removes the old ones.</param>
internal sealed record PublishDiagnosticsParams(string Uri, int? Version, IReadOnlyList<Diagnostic> Diagnostics);
