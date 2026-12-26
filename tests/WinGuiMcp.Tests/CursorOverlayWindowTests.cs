using System.Runtime.InteropServices;
using WinGuiMcp.Action;
using WinGuiMcp.Capture;
using WinGuiMcp.Common;
using WinGuiMcp.Overlay;
using WinGuiMcp.Perception;
using WinGuiMcp.Platform;
using WinGuiMcp.Scenarios;
using WinGuiMcp.Session;
using WinGuiMcp.Tools;

namespace WinGuiMcp.Tests;

/// <summary>
/// wgui-4j3j8 AC-2: while the real overlay is on the screen, the tools see and hit what they would without it. Opens a
/// small white window that never takes the focus, and sends no input. It runs on its own: a window that another test
/// opens or closes at the same time can change the foreground window or cover the test window.
/// </summary>
[Collection("CursorOverlayWindow")]
public sealed class CursorOverlayWindowTests
{
    private const int X = 120, Y = 120, Width = 300, Height = 200;
    private const int PointX = X + 150, PointY = Y + 100;
    private static readonly ActionMark Mark = new(new ScreenRect(X + 60, Y + 60, 180, 80), new ScreenPoint(PointX, PointY));

    [Fact]
    public void TheOverlay_IsInvisibleToTheTools()
    {
        var context = SetThreadDpiAwarenessContext(-4);
        try
        {
            using var target = new TargetWindow();
            var capture = new WindowCapture();
            var foreground = NativeMethods.GetForegroundWindow();
            var before = Pixels();
            Assert.Equal(target.Handle, HitWindow());

            using (var overlay = new CursorOverlay())
            {
                overlay.Show(Mark);
                WaitUntil(() => OverlayWindows().Count(NativeMethods.IsWindowVisible) == 2, "the arrow and the outline are shown");
                var shown = OverlayWindows();

                Assert.Equal(target.Handle, HitWindow());
                Assert.Equal(target.Handle, UiaWindow());
                overlay.Show(Mark); // starting UI Automation can take longer than a mark lasts
                WaitUntil(() => shown.All(NativeMethods.IsWindowVisible), "the overlay is shown again");
                var now = NativeMethods.GetForegroundWindow();
                Assert.True(foreground == now, $"The foreground window changed from {foreground} to {WindowOwnership.Describe(now)}.");
                Assert.DoesNotContain(new WindowEnumerator().ListWindows(null, includeMinimized: true), w => shown.Contains(w.Handle));
                Assert.DoesNotContain(RelatedWindows.Around(target.Handle), w => shown.Contains(w.Handle));
                Assert.DoesNotContain(RelatedWindows.OfSameApp(target.Handle), w => shown.Contains(w.Handle));
                Assert.DoesNotContain(ActionEffects.LookAtDesktop().Windows, shown.Contains);
                Thread.Sleep(100); // let the desktop draw it
                Assert.Equal(before, Pixels());
                Assert.All(shown, hwnd => Assert.True(NativeMethods.IsWindowVisible(hwnd))); // still there after the checks

                // Without the capture exclusion the same screenshot shows it, so it really was drawn there.
                WaitUntil(() =>
                {
                    overlay.Show(Mark);
                    foreach (var hwnd in shown)
                        Assert.True(SetWindowDisplayAffinity(hwnd, 0));
                    return Pixels() != before;
                }, "the overlay is on the screen");

                WaitUntil(() => !OverlayWindows().Any(NativeMethods.IsWindowVisible), "the overlay fades out");
            }
            Assert.Empty(OverlayWindows());

            string Pixels()
            {
                var result = capture.Capture(target.Handle, null, 1.0, forceMethod: WindowCapture.MethodDesktop);
                Assert.False(result.Occluded);
                return result.ImageBase64;
            }
        }
        finally
        {
            SetThreadDpiAwarenessContext(context);
        }
    }

    [Fact]
    public void ChangingOrClosingAWindow_MarksIt()
    {
        var context = SetThreadDpiAwarenessContext(-4);
        try
        {
            using var target = new TargetWindow();
            var indicator = new Recorder();
            var tools = Tools(indicator, null);
            var mark = new ActionMark(new ScreenRect(X, Y, Width, Height), null);

            tools.SetWindowState((int)target.Handle, "normal");
            Assert.Equal([mark], indicator.Marks);
            tools.CloseWindow((int)target.Handle);
            Assert.Equal([mark, mark], indicator.Marks);
        }
        finally
        {
            SetThreadDpiAwarenessContext(context);
        }
    }

    [Theory]
    [InlineData("click")]
    [InlineData("scroll")]
    [InlineData("drag")]
    public void APointOnARefusedWindow_IsNotMarked(string tool)
    {
        var context = SetThreadDpiAwarenessContext(-4);
        try
        {
            using var target = new TargetWindow();
            var indicator = new Recorder();
            var tools = Tools(indicator, new ProtectedWindows(
                new Dictionary<nint, string> { [target.Handle] = ProtectedWindows.ReasonHostWindow }, [], h => h, _ => ""));

            var ex = Assert.Throws<ToolException>(() => tool switch
            {
                "click" => tools.Click(null, PointX, PointY, "left", 1, false),
                "scroll" => tools.Scroll(null, PointX, PointY, "down", 1, false),
                _ => tools.Drag(null, PointX, PointY, null, PointX + 10, PointY, "left", false)
            });

            Assert.Equal(ErrorCodes.TargetNotAllowed, ex.Error.Code);
            Assert.Empty(indicator.Marks);
        }
        finally
        {
            SetThreadDpiAwarenessContext(context);
        }
    }

    /// <summary>Real tools whose input goes nowhere.</summary>
    private static ToolService Tools(IActionIndicator indicator, ProtectedWindows? protectedWindows)
    {
        var windows = new WindowEnumerator();
        var input = new InputSimulator(inputs => (uint)inputs.Length);
        return new ToolService(new SnapshotSession(new SystemClock()), windows, new UiaSnapshotBuilder(), new PatternExecutor(input, windows),
            input, new WindowCapture(), protectedWindows: protectedWindows, indicator: indicator);
    }

    private sealed class Recorder : IActionIndicator
    {
        public List<ActionMark> Marks { get; } = [];
        public void Show(ActionMark mark) => Marks.Add(mark);
    }

    private static nint HitWindow() => NativeMethods.WindowFromPoint(new NativeMethods.POINT { X = PointX, Y = PointY });

    private static nint UiaWindow()
    {
        using var builder = new UiaSnapshotBuilder();
        return builder.Automation.FromPoint(new System.Drawing.Point(PointX, PointY)).Properties.NativeWindowHandle.Value;
    }

    private static List<nint> OverlayWindows()
    {
        var found = new List<nint>();
        NativeMethods.EnumWindows((hwnd, _) =>
        {
            if (CursorOverlay.Owns(hwnd))
                found.Add(hwnd);
            return true;
        }, 0);
        return found;
    }

    private static void WaitUntil(Func<bool> condition, string what)
    {
        for (var i = 0; i < 200; i++)
        {
            if (condition())
                return;
            Thread.Sleep(50);
        }
        Assert.Fail($"Not within 10 s: {what}.");
    }

    /// <summary>A topmost window at a fixed place that never takes the focus.</summary>
    internal sealed class TargetWindow : IDisposable
    {
        private readonly Thread _thread;
        private uint _threadId;

        public nint Handle { get; private set; }

        public TargetWindow(string className = "STATIC", string title = "WinGuiMcp cursor test", nint owner = 0)
        {
            using var ready = new ManualResetEventSlim();
            _thread = new Thread(() =>
            {
                SetThreadDpiAwarenessContext(-4);
                _threadId = NativeMethods.GetCurrentThreadId();
                // Topmost, tool window, no activation; popup, visible, SS_WHITERECT and SS_NOTIFY (without it a static is not hit).
                Handle = CreateWindowExW(0x08000088, className, title, className == "STATIC" ? 0x90000106 : 0x90000000, X, Y, Width, Height, owner, 0, 0, 0);
                ready.Set();
                while (GetMessageW(out var message, 0, 0, 0) > 0)
                    DispatchMessageW(ref message);
                DestroyWindow(Handle);
            }) { IsBackground = true };
            _thread.Start();
            Assert.True(ready.Wait(TimeSpan.FromSeconds(10)));
            Assert.NotEqual(0, Handle);
            Thread.Sleep(200); // painted by its own thread
        }

        public void Dispose()
        {
            PostThreadMessageW(_threadId, 0x0012 /* WM_QUIT */, 0, 0);
            _thread.Join(TimeSpan.FromSeconds(10));
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg { public nint Hwnd; public uint Message; public nint W, L; public uint Time; public int X, Y; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowExW(uint exStyle, string className, string title, uint style, int x, int y, int width, int height,
        nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern int GetMessageW(out Msg message, nint hwnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern nint DispatchMessageW(ref Msg message);
    [DllImport("user32.dll")] private static extern bool PostThreadMessageW(uint thread, uint message, nint w, nint l);
    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(nint hwnd, uint affinity);
}

[CollectionDefinition("CursorOverlayWindow", DisableParallelization = true)]
public sealed class CursorOverlayWindowCollection;
