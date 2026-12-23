using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility;
using Microsoft.VisualStudio.Extensibility.Editor;
using TalosStep.Ide.Protocol;
using TalosStep.VisualStudio.Navigation;

namespace TalosStep.VisualStudio.Shell;

/// <summary>Keeps the text of the open feature and C# files. It only stores it, so it is cheap for a solution without TalosStep.</summary>
[VisualStudioContribution]
internal sealed class DocumentListener(OpenDocuments documents, OpenSnapshots snapshots, UsageBoard board, LastCaret caret) : ExtensionPart, ITextViewOpenClosedListener, ITextViewChangedListener
{
    /// <inheritdoc/>
    public TextViewExtensionConfiguration TextViewExtensionConfiguration => new()
    {
        AppliesTo = [DocumentFilter.FromGlobPattern("**/*.cs", relativePath: false), DocumentFilter.FromGlobPattern("**/*.feature", relativePath: false)],
    };

    /// <inheritdoc/>
    public Task TextViewOpenedAsync(ITextViewSnapshot textView, CancellationToken cancellationToken)
    {
        snapshots.Set(textView.Document);
        documents.Open(textView.Document.Uri.LocalPath, textView.Document.Text.CopyToString());
        Track(textView);
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task TextViewChangedAsync(TextViewChangedArgs args, CancellationToken cancellationToken)
    {
        // Moving the caret is also a change.
        Track(args.AfterTextView);
        if (args.Edits.Count > 0)
        {
            snapshots.Set(args.AfterTextView.Document);
            documents.Update(args.AfterTextView.Document.Uri.LocalPath, args.AfterTextView.Document.Text.CopyToString());
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task TextViewClosedAsync(ITextViewSnapshot textView, CancellationToken cancellationToken)
    {
        string path = textView.Document.Uri.LocalPath;
        if (documents.Close(path))
        {
            snapshots.Remove(path);
            board.Remove(path);
        }

        return Task.CompletedTask;
    }

    private void Track(ITextViewSnapshot view)
    {
        TextPosition place = view.Selection.ActivePosition;
        ITextDocumentSnapshotLine line = place.GetContainingLine();
        caret.Set(new SourcePosition(view.Document.Uri.LocalPath, line.LineNumber + 1, place.Offset - line.Text.Start.Offset + 1));
    }
}
