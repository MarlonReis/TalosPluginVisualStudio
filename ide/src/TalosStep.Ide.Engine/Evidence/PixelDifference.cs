using System;

namespace TalosStep.Ide.Engine.Evidence;

/// <summary>Marks what changed between two pictures of the same size. It only helps to look, and it never decides a result.</summary>
public static class PixelDifference
{
    private const int BytesPerPixel = 4;

    /// <summary>The recording is compressed, so every colour changes a little.</summary>
    private const int Tolerance = 32;

    /// <summary>Returns a grey copy of the first picture with the changed pixels in red. Both pictures are BGRA and equally long.</summary>
    public static (byte[] Marked, double ChangedShare) Mark(ReadOnlySpan<byte> first, ReadOnlySpan<byte> second)
    {
        byte[] marked = new byte[first.Length];
        int changed = 0;
        for (int start = 0; start < first.Length; start += BytesPerPixel)
        {
            bool isChanged = false;
            int light = 0;
            for (int index = start; index < start + BytesPerPixel - 1; index++)
            {
                isChanged |= Math.Abs(first[index] - second[index]) > Tolerance;
                light += first[index];
            }

            // Lighter than the original, so the marks stand out.
            byte grey = (byte)(128 + (light / 6));
            (marked[start], marked[start + 1], marked[start + 2], marked[start + 3]) =
                isChanged ? ((byte)0, (byte)0, byte.MaxValue, byte.MaxValue) : (grey, grey, grey, byte.MaxValue);
            changed += isChanged ? 1 : 0;
        }

        return (marked, changed / Math.Max(1.0, first.Length / BytesPerPixel));
    }
}
