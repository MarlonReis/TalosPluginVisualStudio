using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Inspector.Tests;

/// <summary>Reads a recording that the real encoder of the framework makes. Each picture shows its own number as black and white bars.</summary>
[TestClass]
public sealed class VideoReaderTests : IDisposable
{
    private const int Width = 1280;
    private const int Height = 720;
    private const int Bits = 8;
    private const int Frames = 40;

    /// <summary>The default of the framework is four pictures each second.</summary>
    private const double FrameMs = 250;

    private readonly string folder = Directory.CreateTempSubdirectory("talosstep-video-").FullName;

    public TestContext TestContext { get; set; } = null!;

    private CancellationToken Token => TestContext.CancellationToken;

    private string Video => Path.Combine(folder, "recording.mp4");

    public void Dispose() => Directory.Delete(folder, recursive: true);

    [TestMethod]
    public async Task ThePictureIsTheOneOfThePosition()
    {
        (TimeSpan At, string Path)[] frames =
            [.. Enumerable.Range(0, Frames).Select(number => (TimeSpan.FromMilliseconds(number * FrameMs), Write(number)))];
        await new FrameEncoder().EncodeAsync(frames, TimeSpan.FromMilliseconds(Frames * FrameMs), Video, Token);
        byte[] before = SHA256.HashData(await File.ReadAllBytesAsync(Video, Token));
        using VideoReader reader = new();

        foreach (int number in new[] { 0, 1, 7, 20, Frames - 1 })
        {
            FrameResult result = await reader.ReadAsync(new FrameRequest(Video, (number * FrameMs) + (FrameMs / 2)), Token);
            Assert.IsNotNull(result.Png);
            Assert.IsLessThanOrEqualTo(1, Math.Abs(Read(result.Png) - number), $"Picture {number}.");
            Assert.IsLessThan(FrameMs, Math.Abs(result.DurationMs - (Frames * FrameMs)));
        }

        // A position after the end is the last picture.
        Assert.IsLessThanOrEqualTo(1, Math.Abs(Read((await reader.ReadAsync(new FrameRequest(Video, 1_000_000), Token)).Png!) - (Frames - 1)));

        // The file did not change, and nobody keeps it open.
        CollectionAssert.AreEqual(before, SHA256.HashData(await File.ReadAllBytesAsync(Video, Token)));
        File.Delete(Video);
    }

    [TestMethod]
    public async Task ADamagedRecordingHasNoPicture()
    {
        await File.WriteAllBytesAsync(Video, [0, 0, 0, 24, .. "ftypmp42"u8, .. new byte[100]], Token);
        using VideoReader reader = new();

        Assert.IsNull((await reader.ReadAsync(new FrameRequest(Video, 0), Token)).Png);
        Assert.IsNull((await reader.ReadAsync(new FrameRequest(Video + ".none", 0), Token)).Png);
    }

    [TestMethod]
    public async Task DifferencesNeedTheSameSize()
    {
        using VideoReader reader = new();
        byte[] first = Draw(5, Width);
        DifferenceResult same = await reader.CompareAsync(new DifferenceRequest(first, first), Token);
        DifferenceResult other = await reader.CompareAsync(new DifferenceRequest(first, Draw(4, Width)), Token);

        Assert.AreEqual(0, same.ChangedShare);
        Assert.AreEqual(1.0 / Bits, other.ChangedShare, 0.001);
        Assert.IsNotNull(other.Png);
        Assert.IsNull((await reader.CompareAsync(new DifferenceRequest(first, Draw(5, Width / 2)), Token)).Png);
        Assert.IsNull((await reader.CompareAsync(new DifferenceRequest(first, [1, 2, 3]), Token)).Png);
    }

    private string Write(int number)
    {
        string path = Path.Combine(folder, $"{number:000}.png");
        File.WriteAllBytes(path, Draw(number, Width));
        return path;
    }

    private static byte[] Draw(int number, int width)
    {
        byte[] pixels = new byte[width * Height * 4];
        for (int index = 0; index < pixels.Length; index++)
        {
            int bit = index / 4 % width * Bits / width;
            pixels[index] = index % 4 == 3 || (number >> bit & 1) == 1 ? byte.MaxValue : (byte)0;
        }

        PngBitmapEncoder encoder = new();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, Height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4)));
        using MemoryStream stream = new();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static int Read(byte[] png)
    {
        using MemoryStream stream = new(png);
        FormatConvertedBitmap picture = new(BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad), PixelFormats.Bgra32, null, 0);
        byte[] line = new byte[picture.PixelWidth * 4];
        picture.CopyPixels(new System.Windows.Int32Rect(0, picture.PixelHeight / 2, picture.PixelWidth, 1), line, line.Length, 0);
        return Enumerable.Range(0, Bits).Sum(bit => line[(((2 * bit) + 1) * picture.PixelWidth / (2 * Bits)) * 4] > 127 ? 1 << bit : 0);
    }
}
