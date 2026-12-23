using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using TalosStep.Ide.Engine.Editing;
using TalosStep.Ide.Engine.Editor;

namespace TalosStep.Ide.Host.Lsp;

// The messages of navigation and edits. See LspMessages.cs.

internal sealed record WorkspaceCapabilities(WorkspaceEditCapabilities? WorkspaceEdit = null, bool ApplyEdit = false);

internal sealed record WorkspaceEditCapabilities(bool DocumentChanges = false, IReadOnlyList<string>? ResourceOperations = null);

/// <summary>Only its presence matters: the client then accepts code actions and not only commands.</summary>
internal sealed record CodeActionCapabilities(JsonElement? CodeActionLiteralSupport = null);

internal sealed record RenameCapabilities(bool PrepareSupport = false);

internal sealed record ReferenceContext(bool IncludeDeclaration = false);

internal sealed record ReferenceParams(TextDocumentIdentifier TextDocument, TextPosition Position, ReferenceContext? Context = null);

internal sealed record CodeActionContext(IReadOnlyList<string>? Only = null);

internal sealed record CodeActionParams(TextDocumentIdentifier TextDocument, TextRange Range, CodeActionContext? Context = null);

internal sealed record CodeAction(string Title, string Kind, Command Command);

/// <param name="Title">What the user sees.</param>
/// <param name="Name">The name that the client sends back.</param>
/// <param name="Arguments">Always one <see cref="EditReference"/>.</param>
internal sealed record Command(
    string Title, [property: JsonPropertyName("command")] string Name, IReadOnlyList<EditReference> Arguments);

[JsonConverter(typeof(JsonStringEnumConverter<EditKind>))]
internal enum EditKind
{
    GenerateSentence,
    GeneratePattern,
    GenerateAll,
    UseNextId,
}

/// <summary>What the user saw when an edit was offered. The edit itself is made again when the user accepts it.</summary>
/// <param name="Uri">The feature.</param>
/// <param name="Kind">What to do.</param>
/// <param name="Line">The line of the feature, from 0.</param>
/// <param name="FeatureStamp">The text of the feature. See <see cref="FileChange.Stamp"/>.</param>
/// <param name="Target">The file to change.</param>
/// <param name="TargetStamp">The text of that file, or empty for a new one.</param>
internal sealed record EditReference(string Uri, EditKind Kind, int Line, string FeatureStamp, string Target, string TargetStamp);

internal sealed record ExecuteCommandParams(string Command, IReadOnlyList<EditReference>? Arguments = null);

internal sealed record RenameParams(TextDocumentIdentifier TextDocument, TextPosition Position, string NewName);

internal sealed record ApplyEditParams(string Label, WorkspaceEdit Edit);

internal sealed record ApplyEditResult(bool Applied);

/// <summary>One of the two has a value. A new file needs the second one.</summary>
internal sealed record WorkspaceEdit(
    IReadOnlyDictionary<string, IReadOnlyList<TextEdit>>? Changes = null, IReadOnlyList<object>? DocumentChanges = null);

internal sealed record DocumentEdit(VersionedDocument TextDocument, IReadOnlyList<TextEdit> Edits);

/// <param name="Uri">The file.</param>
/// <param name="Version">The protocol wants an explicit null for a file that the client did not open here.</param>
internal sealed record VersionedDocument(string Uri, [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] int? Version);

internal sealed record CreateFile(string Kind, string Uri);

internal sealed record ShowMessageParams(int Type, string Message);

internal sealed record MessageAction(string Title);

internal sealed record ShowMessageRequestParams(int Type, string Message, IReadOnlyList<MessageAction> Actions);
