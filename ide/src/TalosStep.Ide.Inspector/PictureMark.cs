using System;
using System.Drawing;

namespace TalosStep.Ide.Inspector;

/// <summary>Draws a frame around the chosen control in a picture that is already covered.</summary>
internal static class PictureMark
{
    private const int Thickness = 3;

    public static void Draw(Frame frame, Rectangle area)
    {
        Rectangle outer = Rectangle.Intersect(Rectangle.Inflate(area, Thickness, Thickness), new Rectangle(0, 0, frame.Width, frame.Height));
        for (int y = outer.Top; y < outer.Bottom; y++)
        {
            for (int x = outer.Left; x < outer.Right; x++)
            {
                if (!area.Contains(x, y))
                {
                    int offset = ((y * frame.Width) + x) * 4;
                    (frame.Bgra[offset], frame.Bgra[offset + 1], frame.Bgra[offset + 2], frame.Bgra[offset + 3]) =
                        (Color.OrangeRed.B, Color.OrangeRed.G, Color.OrangeRed.R, byte.MaxValue);
                }
            }
        }
    }
}
