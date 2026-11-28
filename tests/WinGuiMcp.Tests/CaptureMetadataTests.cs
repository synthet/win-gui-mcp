using WinGuiMcp.Capture;
using WinGuiMcp.Platform;

namespace WinGuiMcp.Tests;

/// <summary>wgui-cy6wh (ADR-0002 B3/B4): screenshot metadata maps image pixels back to the screen.</summary>
public class CaptureMetadataTests
{
    private static NativeMethods.RECT R(int l, int t, int r, int b) => new() { Left = l, Top = t, Right = r, Bottom = b };

    [Fact]
    public void Origin_IsTheSourceOrigin_WithoutRegion()
    {
        Assert.Equal((640, 300), WindowCapture.ImageOrigin(640, 300, null, 800, 600));
    }

    [Fact]
    public void Origin_AddsTheClampedRegionOffset()
    {
        var region = new CaptureRegion { X = 10, Y = 20, Width = 100, Height = 50 };
        Assert.Equal((650, 320), WindowCapture.ImageOrigin(640, 300, region, 800, 600));
        var outside = new CaptureRegion { X = 5000, Y = -7, Width = 100, Height = 50 };
        Assert.Equal((640 + 799, 300), WindowCapture.ImageOrigin(640, 300, outside, 800, 600));
    }

    [Theory]
    [InlineData(1.0, 1.0)]
    [InlineData(0.9995, 1.0)]
    [InlineData(0.5, 0.5)]
    public void Scale_IsTheAppliedFactor(double requested, double applied)
    {
        Assert.Equal(applied, WindowCapture.EffectiveScale(requested));
    }

    [Fact]
    public void Occlusion_OnlyWhenAWindowAboveIntersectsTheTarget()
    {
        var target = R(100, 100, 500, 400);
        Assert.False(WindowCapture.Overlaps(target, []));
        Assert.False(WindowCapture.Overlaps(target, [R(600, 100, 900, 400), R(100, 400, 500, 600)]));   // beside, touching edge
        Assert.True(WindowCapture.Overlaps(target, [R(600, 100, 900, 400), R(450, 350, 700, 700)]));
    }
}
