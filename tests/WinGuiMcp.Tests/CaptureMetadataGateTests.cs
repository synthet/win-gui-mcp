using System.Drawing;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using FlaUI.UIA3;
using Xunit.Abstractions;
using ModelContextProtocol.Protocol;
using WinGuiMcp.Action;
using WinGuiMcp.Capture;
using WinGuiMcp.Common;
using WinGuiMcp.Perception;
using WinGuiMcp.Platform;
using WinGuiMcp.Session;
using WinGuiMcp.Tools;

namespace WinGuiMcp.Tests;

/// <summary>wgui-cy6wh on a real desktop: origin/scale map the image back onto the screen; occlusion is flagged.</summary>
[Collection("Phase1Gate")]
public class CaptureMetadataGateTests(ITestOutputHelper output)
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

    private const uint WsPopup = 0x80000000, WsVisible = 0x10000000, WsChild = 0x40000000;
    private const uint WsExTopmost = 0x8, WsExToolWindow = 0x80, WsExNoActivate = 0x08000000;
    private const uint SsBlackRect = 4, SsWhiteRect = 6;
    private const uint WmQuit = 0x0012;

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg { public nint Hwnd; public uint Message; public nint W, L; public uint Time; public int X, Y; public uint Private; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowExW(uint exStyle, string className, string title, uint style, int x, int y, int cx, int cy,
        nint parent, nint menu, nint instance, nint param);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(nint hWnd);

    [DllImport("user32.dll")]
    private static extern int GetMessageW(out Msg msg, nint hWnd, uint min, uint max);

    [DllImport("user32.dll")]
    private static extern nint DispatchMessageW(ref Msg msg);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostThreadMessageW(uint threadId, uint msg, nint w, nint l);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    /// <summary>A white window with one dark element near its bottom-right corner. It never activates and takes no input.</summary>
    private sealed class MarkerWindow : IDisposable
    {
        private readonly Thread _thread;
        private uint _threadId;

        public nint Handle { get; private set; }
        public nint ElementHandle { get; private set; }

        public MarkerWindow()
        {
            using var ready = new ManualResetEventSlim();
            _thread = new Thread(() =>
            {
                SetThreadDpiAwarenessContext(PerMonitorV2);
                _threadId = GetCurrentThreadId();
                Handle = CreateWindowExW(WsExTopmost | WsExToolWindow | WsExNoActivate, "STATIC", "WinGuiMcp capture mapping test",
                    WsPopup | WsVisible | SsWhiteRect, 120, 120, 909, 609, 0, 0, 0, 0);
                ElementHandle = CreateWindowExW(0, "STATIC", "", WsChild | WsVisible | SsBlackRect, 839, 539, 60, 60, Handle, 0, 0, 0);
                ready.Set();
                while (GetMessageW(out var msg, 0, 0, 0) > 0)
                    DispatchMessageW(ref msg);
                if (Handle != 0)
                    DestroyWindow(Handle);
            }) { IsBackground = true };
            _thread.Start();
            Assert.True(ready.Wait(TimeSpan.FromSeconds(10)));
            Assert.NotEqual(0, Handle);
            Assert.NotEqual(0, ElementHandle);
        }

        public void Dispose()
        {
            PostThreadMessageW(_threadId, WmQuit, 0, 0);
            _thread.Join(TimeSpan.FromSeconds(10));
        }
    }

    /// <summary>wgui-7zzf7 with a window handle: the file holds the image a call without outputPath returns.</summary>
    [Fact]
    public async Task Screenshot_OutputPathSavesTheWindowImage()
    {
        var previous = SetThreadDpiAwarenessContext(PerMonitorV2);
        var root = Path.Combine(Path.GetTempPath(), "wgui-7zzf7-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var window = new MarkerWindow();
            var handle = (int)window.Handle;
            Thread.Sleep(300);   // let the window paint

            var windows = new WindowEnumerator();
            var service = new ToolService(new SnapshotSession(new SystemClock()), windows, new UiaSnapshotBuilder(),
                new PatternExecutor(new InputSimulator(), windows), new InputSimulator(), new WindowCapture()) { CaptureRoot = root };
            var result = await new Phase1Tools(service).Screenshot(handle, outputPath: "window.png");
            var json = Assert.IsType<JsonElement>(result.StructuredContent);
            Assert.False(result.IsError, json.GetRawText());
            output.WriteLine(json.GetRawText());
            Assert.Empty(result.Content.OfType<ImageContentBlock>());

            var path = Path.Combine(root, "window.png");
            var bytes = File.ReadAllBytes(path);
            Assert.Equal(path, json.GetProperty("path").GetString());
            Assert.Equal(bytes.Length, json.GetProperty("bytes").GetInt64());
            Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), json.GetProperty("sha256").GetString());

            var rect = json.GetProperty("windowRect");
            Assert.Equal((120, 120, 909, 609),
                (rect.GetProperty("x").GetInt32(), rect.GetProperty("y").GetInt32(), rect.GetProperty("width").GetInt32(), rect.GetProperty("height").GetInt32()));

            var shot = service.Screenshot(handle, null, 1.0);
            Assert.Equal(shot.CaptureMethod, json.GetProperty("captureMethod").GetString());
            using var saved = new Bitmap(path);
            using var returned = new Bitmap(new MemoryStream(Convert.FromBase64String(shot.ImageBase64)));
            Assert.Equal(returned.Size, saved.Size);
            for (var y = 0; y < saved.Height; y += 7)
            for (var x = 0; x < saved.Width; x += 7)
                Assert.Equal(returned.GetPixel(x, y), saved.GetPixel(x, y));
            // The dark element (a system color, not pure black) on the light window: the window itself was captured.
            Assert.InRange(saved.GetPixel(869, 569).G, 0, 127);
            Assert.InRange(saved.GetPixel(400, 300).G, 200, 255);
        }
        finally
        {
            SetThreadDpiAwarenessContext(previous);
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>AC-2 as written: the element's image-space center maps onto its UIA bbox center within 2 px.</summary>
    [Theory]
    [InlineData(1.0)]
    [InlineData(0.5)]
    [InlineData(0.3)]
    [InlineData(0.1)]
    public void Screenshot_ElementCenterMapsOntoItsUiaCenterWithin2px(double scale)
    {
        var previous = SetThreadDpiAwarenessContext(PerMonitorV2);
        try
        {
            using var tools = TestServiceFactoryExtensions.CreateDisposable();
            using var window = new MarkerWindow();
            var handle = (int)window.Handle;
            Thread.Sleep(300);   // let the window paint

            using var automation = new UIA3Automation();
            var bbox = automation.FromHandle(window.ElementHandle).BoundingRectangle;
            Assert.Equal(new Size(60, 60), bbox.Size);

            var shot = tools.Service.Screenshot(handle, null, scale);
            using var image = new Bitmap(new MemoryStream(Convert.FromBase64String(shot.ImageBase64)));
            double sumX = 0, sumY = 0, weight = 0;
            // The element is the only dark area; the half it sits in skips any border on the other sides.
            for (var y = image.Height / 2; y < image.Height; y++)
            for (var x = image.Width / 2; x < image.Width; x++)
            {
                double v = 255 - image.GetPixel(x, y).G;
                sumX += v * (x + 0.5);
                sumY += v * (y + 0.5);
                weight += v;
            }

            Assert.True(weight > 0, "the element is not visible in the capture");
            var dx = shot.Origin.X + sumX / weight / shot.Scale - (bbox.X + bbox.Width / 2.0);
            var dy = shot.Origin.Y + sumY / weight / shot.Scale - (bbox.Y + bbox.Height / 2.0);
            output.WriteLine($"{shot.CaptureMethod} at scale {scale}: off by ({dx:F2},{dy:F2}) px");
            Assert.True(Math.Abs(dx) <= 2 && Math.Abs(dy) <= 2,
                $"{shot.CaptureMethod} at scale {scale}: mapped center is off by ({dx:F2},{dy:F2}) px");
        }
        finally
        {
            SetThreadDpiAwarenessContext(previous);
        }
    }
}
