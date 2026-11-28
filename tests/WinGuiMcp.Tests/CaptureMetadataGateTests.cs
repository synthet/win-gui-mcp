using System.Drawing;
using System.Runtime.InteropServices;
using System.Text.Json;
using WinGuiMcp.Capture;
using WinGuiMcp.Common;

namespace WinGuiMcp.Tests;

/// <summary>wgui-cy6wh on a real desktop: origin/scale map the image back onto the screen; occlusion is flagged.</summary>
[Collection("Phase1Gate")]
public class CaptureMetadataGateTests
{
    [DllImport("user32.dll")]
    private static extern nint SetThreadDpiAwarenessContext(nint context);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(nint hWnd, int cmd);

    private static readonly nint PerMonitorV2 = -4;
    private const int SwRestore = 9;
    private const uint SwpShowWindow = 0x0040;

    private static Bitmap Decode(CaptureResult r) => new(new MemoryStream(Convert.FromBase64String(r.ImageBase64)));

    private static int Handle(object launch)
    {
        using var doc = JsonDocument.Parse(ToolResponse.Serialize(launch));
        return doc.RootElement.GetProperty("handle").GetInt32();
    }

    /// <summary>Offset (dx, dy) in [-r, r] that best aligns the window image's top band onto the desktop image.</summary>
    private static (int Dx, int Dy, double Score) BestOffset(Bitmap window, Bitmap desktop, int originX, int originY, int r)
    {
        var best = (Dx: 0, Dy: 0, Score: double.MaxValue);
        var band = Math.Min(window.Height - 1, 120);
        for (var dy = -r; dy <= r; dy++)
        for (var dx = -r; dx <= r; dx++)
        {
            double sum = 0; var n = 0;
            for (var y = 4; y < band; y += 3)
            for (var x = 4; x < window.Width - 4; x += 5)
            {
                var sx = originX + x + dx; var sy = originY + y + dy;
                if (sx < 0 || sy < 0 || sx >= desktop.Width || sy >= desktop.Height) continue;
                var a = window.GetPixel(x, y); var b = desktop.GetPixel(sx, sy);
                sum += Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);
                n++;
            }
            var score = n == 0 ? double.MaxValue : sum / n;
            if (score < best.Score) best = (dx, dy, score);
        }
        return best;
    }

    [Fact]
    public void Screenshot_OriginMapsTheImageOntoTheScreenWithin2px()
    {
        var previous = SetThreadDpiAwarenessContext(PerMonitorV2);
        try
        {
            using var tools = TestServiceFactoryExtensions.CreateDisposable();
            using var launched = new LaunchedAppScope();
            var launch = tools.Service.LaunchApp("notepad.exe", null, null, 15000);
            launched.Track(launch);
            var handle = Handle(launch);
            ShowWindow(handle, SwRestore);
            SetWindowPos(handle, 0, 120, 120, 900, 600, SwpShowWindow);
            GateTestHelpers.TryFocus(tools.Service, handle);
            Thread.Sleep(600);

            var capture = new WindowCapture();
            var window = capture.Capture(handle, null, 1.0);
            var full = capture.Capture(null, null, 1.0);
            Assert.Equal(WindowCapture.MethodDesktop, full.CaptureMethod);
            Assert.Equal((0, 0), (full.OriginX, full.OriginY));
            Assert.NotNull(window.WindowRect);

            using var wb = Decode(window);
            using var db = Decode(full);
            var (dx, dy, score) = BestOffset(wb, db, window.OriginX, window.OriginY, 8);
            Assert.True(Math.Abs(dx) <= 2 && Math.Abs(dy) <= 2,
                $"{window.CaptureMethod}: image is offset ({dx},{dy}) from origin ({window.OriginX},{window.OriginY}); score {score:F1}");

            var half = capture.Capture(handle, new CaptureRegion { X = 10, Y = 20, Width = 300, Height = 100 }, 0.5);
            Assert.Equal(0.5, half.Scale);
            Assert.Equal((window.OriginX + 10, window.OriginY + 20), (half.OriginX, half.OriginY));
            Assert.Equal(150, half.Width);
        }
        finally
        {
            SetThreadDpiAwarenessContext(previous);
        }
    }

    [Fact]
    public void Screenshot_DesktopFallbackFlagsACoveredWindow()
    {
        var previous = SetThreadDpiAwarenessContext(PerMonitorV2);
        try
        {
            using var tools = TestServiceFactoryExtensions.CreateDisposable();
            using var launched = new LaunchedAppScope();
            var target = Handle(tools.Service.LaunchApp("notepad.exe", null, null, 15000));
            launched.TrackHandle(target);
            ShowWindow(target, SwRestore);
            SetWindowPos(target, 0, 120, 120, 700, 500, SwpShowWindow);

            var coverLaunch = tools.Service.LaunchApp("calc.exe", null, null, 15000);
            launched.Track(coverLaunch);
            var cover = Handle(coverLaunch);
            ShowWindow(cover, SwRestore);
            SetWindowPos(cover, 0, 400, 300, 500, 500, SwpShowWindow);
            GateTestHelpers.TryFocus(tools.Service, cover);
            Thread.Sleep(800);

            var capture = new WindowCapture();
            var covered = capture.Capture(target, null, 1.0, forceMethod: WindowCapture.MethodDesktop);
            Assert.Equal(WindowCapture.MethodDesktop, covered.CaptureMethod);
            Assert.True(covered.Occluded);

            var top = capture.Capture(cover, null, 1.0, forceMethod: WindowCapture.MethodDesktop);
            Assert.False(top.Occluded);

            var normal = capture.Capture(target, null, 1.0);
            Assert.NotEqual(WindowCapture.MethodDesktop, normal.CaptureMethod);
            Assert.False(normal.Occluded);   // only the desktop fallback can show another window
        }
        finally
        {
            SetThreadDpiAwarenessContext(previous);
        }
    }
}
