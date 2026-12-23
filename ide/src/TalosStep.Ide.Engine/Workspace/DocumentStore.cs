using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using TalosStep.Gherkin;
using TalosStep.Ide.Engine.Projects;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Workspace;

/// <summary>The current text of each file: the one in the editor when there is one, or else the one on disk.</summary>
internal sealed class DocumentStore(int fileSizeLimit)
{
    private readonly Lock gate = new();
    private readonly Dictionary<string, DocumentChange> changes = new(ProjectPaths.Comparer);

    /// <summary>Returns false for a change that is not newer than the known one.</summary>
    public bool TryApply(DocumentChange change)
    {
        lock (gate)
        {
            if (changes.TryGetValue(change.Path, out DocumentChange? known) && change.Version <= known.Version)
            {
                return false;
            }

            changes[change.Path] = change;
            return true;
        }
    }

    public DocumentText Read(string path)
    {
        DocumentChange? change;
        lock (gate)
        {
            changes.TryGetValue(path, out change);
        }

        int version = change?.Version ?? 0;
        if (change?.Text is { } text)
        {
            return text.Length > fileSizeLimit
                ? new DocumentText(version, null, DiagnosticCode.TooLarge)
                : new DocumentText(version, text, null);
        }

        try
        {
            // The reader of the framework refuses bytes that are not UTF-8.
            return new FileInfo(path).Length > fileSizeLimit
                ? new DocumentText(version, null, DiagnosticCode.TooLarge)
                : new DocumentText(version, FeatureSource.Load(path).Text, null);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return new DocumentText(version, null, null);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            return new DocumentText(version, null, DiagnosticCode.Unreadable);
        }
    }
}

/// <param name="Version">The version that the client gave, or 0 for a file that never changed.</param>
/// <param name="Text">The text, or null when there is none.</param>
/// <param name="Problem">Why the text is missing. Null together with a null text means that the file does not exist.</param>
internal sealed record DocumentText(int Version, string? Text, DiagnosticCode? Problem);
