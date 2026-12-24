using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace WinGuiMcp.Overlay;

/// <summary>Draws the arrow and the outline. Orange with a white edge, so neither is taken for the real mouse pointer.</summary>
internal static class CursorArt
{
    private static readonly Color Accent = Color.FromArgb(255, 255, 98, 0);
    private static readonly PointF[] Pointer = [new(0, 0), new(0, 17), new(4, 13.2f), new(6.8f, 19.6f), new(9.6f, 18.4f), new(6.8f, 12.2f), new(12.2f, 12.2f)];

    /// <summary>The arrow; its tip is at (<paramref name="tip"/>, <paramref name="tip"/>) in the image.</summary>
    public static Bitmap Arrow(float scale, out int tip)
    {
        var size = 1.5f * scale;
        tip = (int)Math.Ceiling(3 * scale);
        var bitmap = new Bitmap(2 * tip + (int)Math.Ceiling(13 * size), 2 * tip + (int)Math.Ceiling(20 * size), PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TranslateTransform(tip, tip);
        g.ScaleTransform(size, size);
        using var edge = new Pen(Color.White, 2.4f) { LineJoin = LineJoin.Round };
        using var fill = new SolidBrush(Accent);
        g.DrawPolygon(edge, Pointer);
        g.FillPolygon(fill, Pointer);
        return bitmap;
    }

    /// <summary>
    /// The outline just outside <paramref name="area"/>, or just inside it: outside a maximized window is off the screen. Cut to <paramref name="screen"/>: an element can be far larger than
    /// the screen. Null when none of it is on the screen. <paramref name="bounds"/> is where the image belongs.
    /// </summary>
    public static Bitmap? Outline(Rectangle area, Rectangle screen, float scale, bool inside, out Rectangle bounds)
    {
        var line = Math.Max(2, (int)Math.Round(3 * scale));
        var frame = Rectangle.Inflate(area, inside ? -line : line, inside ? -line : line);
        bounds = Rectangle.Intersect(Rectangle.Inflate(frame, line, line), screen);
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return null;

        var bitmap = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bitmap);
        g.TranslateTransform(-bounds.X, -bounds.Y);
        using var edge = new Pen(Color.FromArgb(200, Color.White), line + 2);
        using var stroke = new Pen(Accent, line);
        g.DrawRectangle(edge, frame);
        g.DrawRectangle(stroke, frame);
        return bitmap;
    }
}
