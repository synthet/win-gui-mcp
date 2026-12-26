using System.Drawing;
using System.Drawing.Text;
using WinGuiMcp.Capture;

namespace WinGuiMcp.Tests;

/// <summary>wgui-4mx5e: a blinking caret is no change, a scroll of one notch is one (ADR-0002 M4). Drawn images, no window.</summary>
public sealed class FrameHashTests
{
    [Theory]
    [InlineData(400, 300, 14)]
    [InlineData(1280, 800, 16)]
    [InlineData(1920, 1080, 16)]
    [InlineData(3840, 2160, 28)]
    public void ACaret_IsNoChange_AndAScrollOfOneNotch_IsOne(int width, int height, int textSize)
    {
        var line = textSize * 5 / 4;
        using var before = Page(width, height, textSize, firstLine: 0);
        var hash = FrameHash.Of(before);

        for (var place = 1; place <= 5; place++)
        {
            using var caret = Page(width, height, textSize, firstLine: 0);
            using (var g = Graphics.FromImage(caret))
                g.FillRectangle(Brushes.Black, width * place / 7, height * place / 7, Math.Max(1, textSize / 14), line);
            Assert.True(FrameHash.Of(caret).IsUnchangedFrom(hash), $"caret at place {place}");
        }

        using var scrolled = Page(width, height, textSize, firstLine: 3);
        Assert.False(FrameHash.Of(scrolled).IsUnchangedFrom(hash));
    }

    /// <summary>The hash compares neighbours, so it is the same for every even area.</summary>
    [Theory]
    [InlineData(255, 0, 0, 0, 128, 0)]
    [InlineData(255, 255, 255, 230, 230, 230)]
    public void AnEvenArea_ThatGetsAnotherColour_IsAChange(int r1, int g1, int b1, int r2, int g2, int b2)
    {
        var first = Even(Color.FromArgb(r1, g1, b1));
        var second = Even(Color.FromArgb(r2, g2, b2));

        Assert.Equal(first.Hash, second.Hash);
        Assert.False(second.IsUnchangedFrom(first));
        Assert.True(first.IsUnchangedFrom(first));

        static FrameHash Even(Color colour)
        {
            using var image = new Bitmap(120, 90);
            using (var g = Graphics.FromImage(image))
                g.Clear(colour);
            return FrameHash.Of(image);
        }
    }

    /// <summary>Wide enough that one cell holds more pixels of a line than fit in one partial sum.</summary>
    [Fact]
    public void EveryPixelCounts()
    {
        using var image = new Bitmap(17 * 300, 16);
        using (var g = Graphics.FromImage(image))
        {
            g.Clear(Color.White);
            g.FillRectangle(Brushes.Black, 300 * 8, 0, 300, 16);
        }

        var hash = FrameHash.Of(image);

        Assert.Equal(string.Concat(Enumerable.Repeat("0100", 16)), hash.Hash); // only cell 7 is brighter than its neighbour
        Assert.Equal((240, 240, 240), (hash.Red, hash.Green, hash.Blue));
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(5, 3)]
    [InlineData(17, 1)]
    public void ASmallImage_HasAHashToo(int width, int height)
    {
        using var image = new Bitmap(width, height);
        using (var g = Graphics.FromImage(image))
            g.Clear(Color.FromArgb(10, 20, 30));

        var hash = FrameHash.Of(image);

        Assert.Equal(new string('0', 64), hash.Hash);
        Assert.Equal((10, 20, 30), (hash.Red, hash.Green, hash.Blue));
    }

    [Fact]
    public void Distance_CountsBits()
    {
        Assert.Equal(0, FrameHash.Distance("00ff", "00ff"));
        Assert.Equal(9, FrameHash.Distance("00ff", "0100"));
    }

    private static Bitmap Page(int width, int height, int textSize, int firstLine)
    {
        string[] words = ["window", "a", "snapshot", "of", "the", "text", "longer", "to", "scroll", "is"];
        var image = new Bitmap(width, height);
        using var g = Graphics.FromImage(image);
        g.Clear(Color.White);
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using var font = new Font(FontFamily.GenericMonospace, textSize, GraphicsUnit.Pixel);
        var step = textSize * 5 / 4;
        for (var i = 0; i * step < height; i++)
        {
            var random = new Random(i + firstLine);
            var text = string.Join(' ', Enumerable.Range(0, random.Next(0, 40)).Select(_ => words[random.Next(words.Length)]));
            g.DrawString(text, font, Brushes.Black, 4, i * step);
        }
        return image;
    }
}
