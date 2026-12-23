using System.Collections.Generic;

namespace TalosStep.Ide.Protocol;

/// <summary>Names one project. Used by <c>features/list</c>, <c>bindings/list</c> and <c>projects/close</c>.</summary>
public sealed class ProjectRequest
{
    /// <summary>Absolute path of the <c>.csproj</c> file.</summary>
    public required string ProjectFile { get; init; }
}

/// <summary>Names one feature of a project. Used by <c>features/analyze</c> and <c>steps/match</c>.</summary>
public sealed class FeatureRequest
{
    /// <summary>Absolute path of the <c>.csproj</c> file.</summary>
    public required string ProjectFile { get; init; }

    /// <summary>Absolute path of the <c>.feature</c> file.</summary>
    public required string Path { get; init; }

    /// <summary>The text in the editor, or null to use the last known text.</summary>
    public string? Text { get; init; }

    /// <summary>The version of <see cref="Text"/>. See <see cref="DocumentChange.Version"/>.</summary>
    public int Version { get; init; }
}

/// <summary>Tells the helper process that files changed. The next request applies all pending changes at once.</summary>
public sealed class ChangeDocumentsRequest
{
    public required IReadOnlyList<DocumentChange> Changes { get; init; }
}

/// <summary>A new state of one file.</summary>
public sealed class DocumentChange
{
    /// <summary>Absolute path of the file.</summary>
    public required string Path { get; init; }

    /// <summary>
    /// Must grow with every change of the same path during the session, also after the editor closed. A change that is not newer than
    /// the last one is ignored.
    /// </summary>
    public required int Version { get; init; }

    /// <summary>The text in the editor, or null when the file on disk is the current one, also after it was deleted.</summary>
    public string? Text { get; init; }
}
