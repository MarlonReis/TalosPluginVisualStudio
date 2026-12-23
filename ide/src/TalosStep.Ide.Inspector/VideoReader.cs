using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TalosStep.Ide.Engine.Evidence;
using TalosStep.Ide.Host.Inspection;
using TalosStep.Ide.Protocol;
using Windows.Media.Editing;
using Windows.Storage;

namespace TalosStep.Ide.Inspector;

/// <summary>Uses the media components of Windows. One picture at a time, because each one opens the whole recording.</summary>
internal sealed class VideoReader : IVideoReader, IDisposable
{
    /// <summary>The size that the framework records.</summary>
    private const int Width = 1280;
    private const int Height = 720;

    /// <summary>Less than one picture at 30 pictures a second, so the end still has one.</summary>
    private static readonly TimeSpan _beforeEnd = TimeSpan.FromMilliseconds(20);
    private readonly SemaphoreSlim gate = new(1);

    public async Task<FrameResult> ReadAsync(FrameRequest request, CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        MediaComposition composition = new();
        try
        {
            StorageFile file = await StorageFile.GetFileFromPathAsync(request.VideoPath).AsTask(cancellationToken).ConfigureAwait(false);
            composition.Clips.Add(await MediaClip.CreateFromFileAsync(file).AsTask(cancellationToken).ConfigureAwait(false));
            TimeSpan last = composition.Duration > _beforeEnd ? composition.Duration - _beforeEnd : TimeSpan.Zero;
            TimeSpan wanted = TimeSpan.FromMilliseconds(Math.Clamp(request.OffsetMs, 0, last.TotalMilliseconds));
            using Windows.Graphics.Imaging.ImageStream image = await composition
                .GetThumbnailAsync(wanted, Width, Height, VideoFramePrecision.NearestFrame).AsTask(cancellationToken).ConfigureAwait(false);
            using Stream source = image.AsStreamForRead();
            return new FrameResult(ToPng(BitmapFrame.Create(source, BitmapCreateOptions.None, BitmapCacheOption.OnLoad)), composition.Duration.TotalMilliseconds);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or COMException or NotSupportedException)
        {
            // A damaged recording, or Windows without the media components.
            return new FrameResult(null, 0);
        }
        finally
        {
            // Without its clips, the composition closes the file.
            composition.Clips.Clear();
            gate.Release();
        }
    }

    public Task<DifferenceResult> CompareAsync(DifferenceRequest request, CancellationToken cancellationToken) => Task.Run(
        () =>
        {
            try
            {
                (byte[] first, int width, int height) = Read(request.First);
                (byte[] second, int otherWidth, int otherHeight) = Read(request.Second);
                if ((width, height) != (otherWidth, otherHeight))
                {
                    return new DifferenceResult(null, 0);
                }

                (byte[] marked, double share) = PixelDifference.Mark(first, second);
                return new DifferenceResult(ToPng(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, marked, width * 4)), share);
            }
            catch (Exception exception) when (exception is IOException or FileFormatException or NotSupportedException or COMException or OverflowException)
            {
                return new DifferenceResult(null, 0);
            }
        },
        cancellationToken);

    public void Dispose() => gate.Dispose();

    private static (byte[] Pixels, int Width, int Height) Read(byte[] png)
    {
        using MemoryStream stream = new(png);
        FormatConvertedBitmap picture = new(BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad), PixelFormats.Bgra32, null, 0);
        byte[] pixels = new byte[checked(picture.PixelWidth * picture.PixelHeight * 4)];
        picture.CopyPixels(pixels, picture.PixelWidth * 4, 0);
        return (pixels, picture.PixelWidth, picture.PixelHeight);
    }

    private static byte[] ToPng(BitmapSource picture)
    {
        PngBitmapEncoder encoder = new();
        encoder.Frames.Add(BitmapFrame.Create(picture));
        using MemoryStream png = new();
        encoder.Save(png);
        return png.ToArray();
    }
}
