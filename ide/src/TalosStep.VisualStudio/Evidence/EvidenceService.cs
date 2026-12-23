using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using TalosStep.Ide.Protocol;
using TalosStep.VisualStudio.Screens;

namespace TalosStep.VisualStudio.Evidence;

/// <summary>One picture as bytes, and the path of the copy that the window shows.</summary>
internal sealed record ShownPicture(byte[] Png, string Path);

/// <summary>Reads evidence through the helper processes and makes the pictures for the window.</summary>
internal sealed class EvidenceService(InspectorService helpers, FrameStore store)
{
    public Task<EvidenceResult> ReadAsync(EvidenceRequest request, CancellationToken cancellationToken) =>
        helpers.InvokeHostAsync<EvidenceResult>(ProtocolInfo.ReadEvidenceMethod, request, cancellationToken);

    public Task<EvidenceComparison> CompareAsync(EvidenceRequest request, CancellationToken cancellationToken) =>
        helpers.InvokeHostAsync<EvidenceComparison>(ProtocolInfo.CompareEvidenceMethod, request, cancellationToken);

    public Task<EvidenceList> ListAsync(string project, CancellationToken cancellationToken) =>
        helpers.InvokeHostAsync<EvidenceList>(ProtocolInfo.ListEvidenceMethod, new ProjectRequest { ProjectFile = project }, cancellationToken);

    public Task<DeleteEvidenceResult> DeleteAsync(DeleteEvidenceRequest request, CancellationToken cancellationToken) =>
        helpers.InvokeHostAsync<DeleteEvidenceResult>(ProtocolInfo.DeleteEvidenceMethod, request, cancellationToken);

    public Task RestartInspectorAsync(CancellationToken cancellationToken) => helpers.RestartAsync(cancellationToken);

    /// <summary>The picture of the recording at a position, and the length of the recording. The picture is null when Windows cannot read it.</summary>
    public async Task<(ShownPicture? Picture, double? LengthMs)> ReadFrameAsync(string video, double offset, CancellationToken cancellationToken)
    {
        // Positions closer than this have the same picture, because the framework records some pictures each second.
        string key = FormattableString.Invariant($"{video}|{Math.Round(offset / 50)}");
        if (await FindAsync(key, cancellationToken).ConfigureAwait(false) is { } known)
        {
            return (known, null);
        }

        FrameResult frame = await helpers.InvokeAsync<FrameResult>(ProtocolInfo.FrameMethod, new FrameRequest(video, offset), cancellationToken)
            .ConfigureAwait(false);
        return frame.Png is { } png ? (await AddAsync(key, png, cancellationToken).ConfigureAwait(false), frame.DurationMs) : (null, null);
    }

    /// <summary>A copy of a picture of the evidence, or null when it is gone. The original is closed at once.</summary>
    public async Task<ShownPicture?> ReadPictureAsync(EvidencePicture picture, CancellationToken cancellationToken)
    {
        if (await FindAsync(picture.Path, cancellationToken).ConfigureAwait(false) is { } known)
        {
            return known;
        }

        return await ReadFileAsync(picture.Path, cancellationToken).ConfigureAwait(false) is { } png
            ? await AddAsync(picture.Path, png, cancellationToken).ConfigureAwait(false)
            : null;
    }

    /// <summary>Marks what changed. The picture is null when the sizes are different.</summary>
    public async Task<(ShownPicture? Picture, double Share)> MarkAsync(ShownPicture current, ShownPicture passed, CancellationToken cancellationToken)
    {
        DifferenceResult result = await helpers.InvokeAsync<DifferenceResult>(
            ProtocolInfo.DifferenceMethod, new DifferenceRequest(current.Png, passed.Png), cancellationToken).ConfigureAwait(false);
        return result.Png is { } png
            ? (await AddAsync($"{current.Path}|{passed.Path}", png, cancellationToken).ConfigureAwait(false), result.ChangedShare)
            : (null, 0);
    }

    /// <summary>Deletes the copies.</summary>
    public void Clear() => store.Clear();

    private async Task<ShownPicture?> FindAsync(string key, CancellationToken cancellationToken) =>
        store.Find(key) is { } path && await ReadFileAsync(path, cancellationToken).ConfigureAwait(false) is { } png ? new ShownPicture(png, path) : null;

    private async Task<ShownPicture> AddAsync(string key, byte[] png, CancellationToken cancellationToken) =>
        new(png, await store.AddAsync(key, png, cancellationToken).ConfigureAwait(false));

    private static async Task<byte[]?> ReadFileAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            using FileStream file = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using MemoryStream copy = new();
            await file.CopyToAsync(copy, cancellationToken).ConfigureAwait(false);
            return copy.ToArray();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
