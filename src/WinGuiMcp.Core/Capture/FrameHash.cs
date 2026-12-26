using System.Drawing;
using System.Drawing.Imaging;
using System.Numerics;
using System.Runtime.InteropServices;

namespace WinGuiMcp.Capture;

/// <summary>
/// A 256-bit dHash of an image and its average colour (ADR-0002 M4). Each bit says whether one of 17 x 16 grey cells is
/// brighter than the cell on its right. A cell is the rounded average of all its pixels, so an even area compares as equal.
/// </summary>
internal readonly record struct FrameHash(string Hash, int Red, int Green, int Blue)
{
    private const int Columns = 17;
    private const int Rows = 16;

    /// <summary>Two images whose hashes differ in at most this many bits count as unchanged.</summary>
    public const int MaxDistance = 3;

    /// <summary>
    /// The hash compares neighbours, so it does not see an even area that gets another colour. A larger change than this
    /// of the average of a colour channel (0 to 255) counts too.
    /// </summary>
    public const int MaxColourShift = 8;

    public static FrameHash Of(Bitmap image)
    {
        var (width, height) = (image.Width, image.Height);
        var cells = new (long Red, long Green, long Blue)[Rows, Columns];
        var data = image.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        try
        {
            var buffer = new byte[width * 4];
            var line = new (long Red, long Green, long Blue)[Columns];
            for (var y = 0; y < height; y++)
            {
                Marshal.Copy(data.Scan0 + y * data.Stride, buffer, 0, buffer.Length);
                var pixels = MemoryMarshal.Cast<byte, uint>(buffer.AsSpan());
                for (var column = 0; column < Columns; column++)
                {
                    var (from, to) = Span(column, Columns, width);
                    uint redBlue = 0, green = 0;
                    long red = 0, blue = 0;
                    var added = 0;
                    foreach (var pixel in pixels[from..to])
                    {
                        redBlue += pixel & 0x00FF00FF;
                        green += (pixel >> 8) & 0xFF;
                        if (++added % 256 == 0) // two sums share a number: empty it before the lower one overflows
                        {
                            red += redBlue >> 16;
                            blue += redBlue & 0xFFFF;
                            redBlue = 0;
                        }
                    }
                    line[column] = (red + (redBlue >> 16), green, blue + (redBlue & 0xFFFF));
                }
                for (var row = 0; row < Rows; row++)
                {
                    var (from, to) = Span(row, Rows, height);
                    if (y < from || y >= to)
                        continue;
                    for (var column = 0; column < Columns; column++)
                    {
                        ref var cell = ref cells[row, column];
                        cell = (cell.Red + line[column].Red, cell.Green + line[column].Green, cell.Blue + line[column].Blue);
                    }
                }
            }
        }
        finally
        {
            image.UnlockBits(data);
        }

        var bits = new byte[Rows * (Columns - 1) / 8];
        var grey = new long[Columns];
        long totalRed = 0, totalGreen = 0, totalBlue = 0, total = 0;
        for (var row = 0; row < Rows; row++)
        {
            var (top, bottom) = Span(row, Rows, height);
            for (var column = 0; column < Columns; column++)
            {
                var (left, right) = Span(column, Columns, width);
                var count = (long)(right - left) * (bottom - top);
                var (red, green, blue) = cells[row, column];
                grey[column] = (77 * red + 150 * green + 29 * blue + 128 * count) / (256 * count);
                totalRed += red;
                totalGreen += green;
                totalBlue += blue;
                total += count;
            }
            for (var column = 0; column < Columns - 1; column++)
            {
                if (grey[column] > grey[column + 1])
                    bits[(row * (Columns - 1) + column) / 8] |= (byte)(0x80 >> (column % 8));
            }
        }

        return new FrameHash(Convert.ToHexString(bits).ToLowerInvariant(), (int)(totalRed / total), (int)(totalGreen / total), (int)(totalBlue / total));
    }

    /// <summary>The number of bits in which two hashes differ.</summary>
    public static int Distance(string a, string b) =>
        Convert.FromHexString(a).Zip(Convert.FromHexString(b), (x, y) => BitOperations.PopCount((uint)(x ^ y))).Sum();

    public bool IsUnchangedFrom(FrameHash other) =>
        Distance(Hash, other.Hash) <= MaxDistance &&
        Math.Abs(Red - other.Red) <= MaxColourShift &&
        Math.Abs(Green - other.Green) <= MaxColourShift &&
        Math.Abs(Blue - other.Blue) <= MaxColourShift;

    /// <summary>The pixels of one cell. In an image with fewer pixels than cells, neighbouring cells share a pixel.</summary>
    private static (int From, int To) Span(int cell, int cells, int pixels)
    {
        var from = (int)((long)cell * pixels / cells);
        return (from, Math.Max(from + 1, (int)((long)(cell + 1) * pixels / cells)));
    }
}
