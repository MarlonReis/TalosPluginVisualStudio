#pragma warning disable VSEXTPREVIEW_CODELENS, VSEXTPREVIEW_TAGGERS // Previews in 17.14. docs/architecture.md records the risk.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Extensibility.Editor;
using TalosStep.VisualStudio.Navigation;

namespace TalosStep.VisualStudio.Shell;

/// <summary>The newest version of each open file. Tags need the same version that the helper process read.</summary>
internal sealed class OpenSnapshots
{
    private readonly ConcurrentDictionary<string, ITextDocumentSnapshot> files = new(StringComparer.OrdinalIgnoreCase);

    public ITextDocumentSnapshot? Find(string path) => files.GetValueOrDefault(path);

    public void Set(ITextDocumentSnapshot document) => files[document.Uri.LocalPath] = document;

    public void Remove(string path) => files.TryRemove(path, out _);
}

/// <summary>
/// Makes the tags of a file again after a pause in typing, in this file or in any other open one, because a feature changes the usages of a
/// definition. Visual Studio moves the old tags meanwhile.
/// </summary>
internal abstract class LensTagger : TextViewTagger<CodeLensTag>
{
    private static readonly TimeSpan _pause = TimeSpan.FromMilliseconds(500);

    private readonly OpenDocuments documents;
    private readonly DelayedAction refresh;
    private readonly OpenSnapshots snapshots;
    private volatile string? path;

    protected LensTagger(OpenDocuments documents, OpenSnapshots snapshots, OutputLog log)
    {
        this.documents = documents;
        this.snapshots = snapshots;
        refresh = new DelayedAction(RefreshAsync, _pause, log);
        documents.Changed += refresh.Request;
    }

    /// <inheritdoc/>
    public override void Dispose()
    {
        documents.Changed -= refresh.Request;
        refresh.Dispose();
        base.Dispose();
    }

    /// <summary>Makes the tags again after the pause.</summary>
    protected void RequestRefresh() => refresh.Request();

    /// <summary>Makes all tags of a file.</summary>
    protected abstract Task<IEnumerable<TaggedTrackingTextRange<CodeLensTag>>> CreateTagsAsync(
        ITextDocumentSnapshot document, CancellationToken cancellationToken);

    /// <inheritdoc/>
    protected override Task RequestTagsAsync(NormalizedTextRangeCollection requestedRanges, bool recalculateAll, CancellationToken cancellationToken)
    {
        if (requestedRanges.TextDocumentSnapshot is { } document)
        {
            path = document.Uri.LocalPath;
            snapshots.Set(document);
            documents.Update(path, document.Text.CopyToString());
            refresh.Request();
        }

        return Task.CompletedTask;
    }

    private async Task RefreshAsync(CancellationToken cancellationToken)
    {
        if (path is { } current && snapshots.Find(current) is { } document)
        {
            IEnumerable<TaggedTrackingTextRange<CodeLensTag>> tags = await CreateTagsAsync(document, cancellationToken).ConfigureAwait(false);
            await UpdateTagsAsync([new TextRange(document, 0, document.Length)], tags, cancellationToken).ConfigureAwait(false);
        }
    }
}
