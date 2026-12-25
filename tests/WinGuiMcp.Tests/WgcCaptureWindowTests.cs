using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using WinGuiMcp.Capture;

namespace WinGuiMcp.Tests;

/// <summary>
/// Windows.Graphics.Capture on a real window. It silently fell back to PrintWindow for every window before, so these tests
/// ask for the method by name. The window never takes the focus, and no input is sent.
/// </summary>
[Collection("CursorOverlayWindow")]
public sealed class WgcCaptureWindowTests
{
    private const int SwShowMinNoActive = 7;

    [Fact]
    public void ACoveredWindow_IsCapturedByWgcWithTheOriginOfItsFrame() => Run(app =>
    {
        var frame = WindowCapture.ExtendedFrameBounds(app.Handle);
        Assert.NotNull(frame);

        var shot = new WindowCapture().Capture(app.Handle, null, 1.0, forceMethod: WindowCapture.MethodWgc);

        Assert.Equal(WindowCapture.MethodWgc, shot.CaptureMethod);
        Assert.Equal((frame.Value.Left, frame.Value.Top, frame.Value.Width, frame.Value.Height),
            (shot.OriginX, shot.OriginY, shot.Width, shot.Height));
        Assert.False(shot.Occluded);
        using var image = new Bitmap(new MemoryStream(Convert.FromBase64String(shot.ImageBase64)));
        Assert.True(image.GetPixel(image.Width / 2, image.Height * 3 / 4).GetBrightness() > 0.5, "the button fills the window");
    });

    [Fact]
    public void Wgc_IsTheFirstChoice() => Run(app =>
        Assert.Equal(WindowCapture.MethodWgc, new WindowCapture().Capture(app.Handle, null, 1.0).CaptureMethod));

    /// <summary>A minimized window draws no frame, so waiting for one only costs time.</summary>
    [Fact]
    public void AMinimizedWindow_IsNotWaitedFor() => Run(app =>
    {
        ShowWindow(app.Handle, SwShowMinNoActive);
        Assert.True(SpinWait.SpinUntil(() => IsIconic(app.Handle), TimeSpan.FromSeconds(5)));

        var watch = Stopwatch.StartNew();
        Assert.Null(GraphicsCaptureProvider.TryCaptureWindow(app.Handle));
        Assert.InRange(watch.ElapsedMilliseconds, 0, 1000);
    });

    private static void Run(Action<WpfTestWindow> test)
    {
        var context = SetThreadDpiAwarenessContext(-4);
        try
        {
            using var app = new WpfTestWindow(dialog: true);
            test(app);
        }
        finally
        {
            SetThreadDpiAwarenessContext(context);
        }
    }

    [DllImport("user32.dll")] private static extern bool ShowWindow(nint hwnd, int command);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);
}
