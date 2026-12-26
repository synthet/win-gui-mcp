using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using WinGuiMcp.Action;
using WinGuiMcp.Capture;
using WinGuiMcp.Common;
using WinGuiMcp.Perception;
using WinGuiMcp.Platform;
using WinGuiMcp.Session;
using WinGuiMcp.Tools;

namespace WinGuiMcp.Tests;

/// <summary>ADR-0004 with real windows and real screenshots. They never take the focus, and SendInput is replaced.</summary>
[Collection("CursorOverlayWindow")]
public sealed class OutdatedScreenshotWindowTests : IDisposable
{
    private readonly UiaDispatcher _worker = new();
    private readonly SnapshotSession _session = new(new SystemClock());
    private readonly ToolService _tools;
    private int _sent;

    public OutdatedScreenshotWindowTests()
    {
        var windows = new WindowEnumerator();
        var input = new InputSimulator(_ => { _sent++; return 1; }) { CheckTarget = _ => { } };
        _tools = new ToolService(_session, windows, new UiaSnapshotBuilder(), new PatternExecutor(input, windows), input, new WindowCapture(), _worker);
    }

    public void Dispose() => _worker.Dispose();

    public static TheoryData<string, bool> Cases()
    {
        var data = new TheoryData<string, bool>();
        foreach (var action in new[] { "click", "scroll", "drag" })
        {
            data.Add(action, true);
            data.Add(action, false);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void AfterTheWindowMoved_ItGetsNoInput_UntilTheNextScreenshot(string action, bool screen) => Run(app =>
    {
        Shoot(app, screen);
        var (x, y) = Point(app.Dialog);
        Send(action, x, y);
        Assert.True(_sent > 0);

        _sent = 0;
        Move(app.Dialog, 12);
        var error = Assert.Throws<ToolException>(() => Send(action, x, y)).Error;
        Assert.Equal((ErrorCodes.VisibilityMismatch, true, "moved"), (error.Code, error.Details!["stale"], error.Details["reason"]));
        Assert.Equal((int)app.Dialog, error.Details["handle"]);
        Assert.Equal(0, _sent);

        Shoot(app, screen);
        Send(action, x, y);
        Assert.True(_sent > 0);
    });

    /// <summary>The dialog lies over the main window. An image of the main window itself does not show it.</summary>
    [Fact]
    public void AWindowThatTheImageDidNotShow_GetsNoInput() => Run(app =>
    {
        _tools.Screenshot((int)app.Handle, null, 1.0);
        var (x, y) = Point(app.Dialog);

        var error = Assert.Throws<ToolException>(() => Send("click", x, y)).Error;
        Assert.Equal((ErrorCodes.VisibilityMismatch, "otherWindow", (int)app.Dialog), (error.Code, error.Details!["reason"], error.Details["handle"]));
        Assert.Equal(0, _sent);
    });

    [Fact]
    public void AClosedDialog_LeavesTheWindowBehindIt() => Run(app =>
    {
        _tools.Screenshot((int)app.Handle, null, 1.0);
        _tools.Screenshot((int)app.Dialog, null, 1.0);
        var (x, y) = Point(app.Dialog);
        ShowWindow(app.Dialog, 0);

        Send("click", x, y);
        Assert.True(_sent > 0);

        _session.Views.Clear();
        ShowWindow(app.Dialog, 8); // without taking the focus
        _tools.Screenshot((int)app.Dialog, null, 1.0);
        ShowWindow(app.Dialog, 0);
        _sent = 0;
        Assert.Equal("closed", Assert.Throws<ToolException>(() => Send("click", x, y)).Error.Details!["reason"]);
        Assert.Equal(0, _sent);
    });

    [Fact]
    public void ACropShowsOnlyItsPart() => Run(app =>
    {
        _tools.Screenshot((int)app.Dialog, new CaptureRegion { X = 0, Y = 0, Width = 20, Height = 20 }, 1.0);
        var (x, y) = Point(app.Dialog);
        Move(app.Dialog, 12);
        Send("click", x, y);
        Assert.True(_sent > 0);
    });

    [Fact]
    public void AFile_CountsAsAScreenshot() => Run(app =>
    {
        var root = Directory.CreateTempSubdirectory("wgui-outdated-").FullName;
        try
        {
            var windows = new WindowEnumerator();
            var input = new InputSimulator(_ => { _sent++; return 1; }) { CheckTarget = _ => { } };
            var tools = new ToolService(_session, windows, new UiaSnapshotBuilder(), new PatternExecutor(input, windows), input, new WindowCapture(), _worker) { CaptureRoot = root };
            tools.ScreenshotToFile((int)app.Dialog, null, 1.0, "shot.png");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
        var (x, y) = Point(app.Dialog);
        Move(app.Dialog, 12);
        Assert.Equal("moved", Assert.Throws<ToolException>(() => Send("click", x, y)).Error.Details!["reason"]);
    });

    /// <summary>Neither its screenshots nor its points have anything to do with what the agent has seen.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AScenario_IsNotCheckedAndLeavesNothing(bool scenarioStep) => Run(app =>
    {
        Call("screenshot", new JsonObject { ["handle"] = (int)app.Dialog }, scenarioStep);
        var (x, y) = Point(app.Dialog);
        Move(app.Dialog, 12);

        if (scenarioStep)
            Send("click", x, y); // by the agent: the screenshot of the scenario does not count
        else
            Assert.Equal("moved", Assert.Throws<ToolException>(() => Send("click", x, y)).Error.Details!["reason"]);

        Shoot(app, screen: false);
        Move(app.Dialog, 12);
        _sent = 0;
        if (scenarioStep)
            Call("click", new JsonObject { ["x"] = x, ["y"] = y }, scenarioStep);
        else
            Assert.Equal(ErrorCodes.VisibilityMismatch, Assert.Throws<ToolException>(() => Call("click", new JsonObject { ["x"] = x, ["y"] = y }, scenarioStep)).Error.Code);
        Assert.Equal(scenarioStep, _sent > 0);
    });

    private void Shoot(WpfTestWindow app, bool screen) => _tools.Screenshot(screen ? null : (int)app.Dialog, null, 1.0);

    private void Send(string action, int x, int y) => _ = action switch
    {
        "click" => _tools.Click(null, x, y, "left", 1, false),
        "scroll" => _tools.Scroll(null, x, y, "down", 1, false),
        _ => _tools.Drag(null, x, y, null, x + 5, y + 5, "left", false)
    };

    private void Call(string tool, JsonObject args, bool scenarioStep) =>
        ToolCatalogRegistry.ExecuteToolAsync(_tools, tool, args, scenarioStep: scenarioStep).GetAwaiter().GetResult();

    private static (int X, int Y) Point(nint window)
    {
        Assert.True(GetWindowRect(window, out var rect));
        return ((rect.Left + rect.Right) / 2, (rect.Top + rect.Bottom) / 2);
    }

    private static void Move(nint window, int by)
    {
        Assert.True(GetWindowRect(window, out var rect));
        const uint noSize = 1, noZOrder = 4, noActivate = 0x10;
        Assert.True(SetWindowPos(window, 0, rect.Left + by, rect.Top, 0, 0, noSize | noZOrder | noActivate));
    }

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

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out Rect rect);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint hwnd, int command);
    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);
}
