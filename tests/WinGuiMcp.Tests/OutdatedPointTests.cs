using System.Text.Json.Nodes;
using WinGuiMcp.Action;
using WinGuiMcp.Capture;
using WinGuiMcp.Common;
using WinGuiMcp.Perception;
using WinGuiMcp.Platform;
using WinGuiMcp.Session;
using WinGuiMcp.Tools;
using HiddenWindow = WinGuiMcp.Tests.PointInWindowTests.HiddenWindow;

namespace WinGuiMcp.Tests;

/// <summary>
/// ADR-0004 through the tools: what click, scroll and drag do with an outdated point. Headless: the windows are made up,
/// and SendInput and the clock are replaced, so nothing is clicked.
/// </summary>
public sealed class OutdatedPointTests : IDisposable
{
    private const int Main = 2, Terminal = 9;
    private const int X = 150, Y = 150, EndX = 700;

    private static readonly ScreenRect Seen = new(100, 100, 400, 300);
    private static readonly ScreenRect Moved = new(140, 100, 400, 300);

    private readonly UiaDispatcher _worker = new();
    private readonly SnapshotSession _session;
    private readonly ToolService _tools;
    private nint _main = Main;
    private ScreenRect _position = Moved;
    private nint _top = Main, _topAtEnd = Main;
    private System.Action<int> _afterPauses = _ => { };
    private int _pauses, _sent;

    public static TheoryData<string> Actions => ["click", "scroll", "drag"];

    public OutdatedPointTests()
    {
        _session = new SnapshotSession(new SystemClock())
        {
            Views = new ScreenViews { ReadWindows = () => [new(Terminal, 1, new(0, 0, 90, 90)), new(_main, 7, _position)], IsGone = _ => false }
        };
        _session.Views.Add(new ScreenView(Seen, [new(Main, 7, Seen)]));

        var windows = new WindowEnumerator();
        var input = new InputSimulator(events => { _sent++; return (uint)events.Length; });
        _tools = new ToolService(_session, windows, new UiaSnapshotBuilder(), new PatternExecutor(input, windows) { TopWindowAt = At }, input, new WindowCapture(),
            _worker, new ProtectedWindows(new Dictionary<nint, string> { [Terminal] = ProtectedWindows.ReasonHostWindow }, [], h => h, _ => ""))
        {
            Focus = _ => { },
            Foreground = () => _main,
            WindowUnder = At,
            Pause = ms => _afterPauses(_pauses += ms)
        };
    }

    public void Dispose() => _worker.Dispose();

    private nint At(int x, int y) => x == X ? _top : _topAtEnd;

    /// <summary>With <c>handle</c> the server asks Windows about the window, so it has to exist.</summary>
    private HiddenWindow RealMain()
    {
        var window = new HiddenWindow();
        _main = _top = _topAtEnd = window.Handle;
        _session.Views.Clear();
        _session.Views.Add(new ScreenView(Seen, [new(_main, 7, Seen)]));
        return window;
    }

    private ToolException? Run(string action, bool complete = true, nint? handle = null)
    {
        try
        {
            _ = action switch
            {
                "click" => _tools.Click(null, X, Y, "left", 1, false, handle: (int?)handle),
                "scroll" => _tools.Scroll(null, X, Y, "down", 1, false, handle: (int?)handle),
                _ => _tools.Drag(null, X, Y, null, EndX, complete ? Y : null, "left", false, handle: (int?)handle)
            };
            return null;
        }
        catch (ToolException ex)
        {
            return ex;
        }
    }

    /// <summary>A session without an input desktop refuses the input itself, which is after the check.</summary>
    private void AssertGotToTheInput(ToolException? ex) =>
        Assert.True(_sent > 0 || ex?.Error.Code == ErrorCodes.SecureDesktop, $"{ex?.Error.Code}: {ex?.Message}");

    [Theory]
    [MemberData(nameof(Actions))]
    public void AWindowThatMoved_GetsNothing(string action)
    {
        var ex = Run(action);

        Assert.Equal(ErrorCodes.VisibilityMismatch, ex?.Error.Code);
        var details = ex!.Error.Details!;
        Assert.Equal((true, "moved", Main), (details["stale"], details["reason"], details["handle"]));
        Assert.Equal((Seen, Moved), (details["seenRect"], details["currentRect"]));
        Assert.True(details.ContainsKey("relatedWindows"));
        Assert.False(details.ContainsKey("outcomeUnknown"));
        Assert.Equal((0, 200), (_sent, _pauses));
    }

    [Theory]
    [MemberData(nameof(Actions))]
    public void AWindowInItsPlace_GetsTheInputAtOnce(string action)
    {
        _position = Seen;
        AssertGotToTheInput(Run(action));
        Assert.Equal(0, _pauses);
    }

    [Theory]
    [MemberData(nameof(Actions))]
    public void AWindowThatComesBackInTime_GetsTheInput(string action)
    {
        _afterPauses = waited => _position = waited >= 150 ? Seen : Moved;
        AssertGotToTheInput(Run(action));
        Assert.Equal(150, _pauses);
    }

    /// <summary>The window that was there passed the check for protected windows, but the one that gets the input must pass it.</summary>
    [Theory]
    [MemberData(nameof(Actions))]
    public void AProtectedWindowThatComesToThePointMeanwhile_GetsNothing(string action)
    {
        _afterPauses = _ => _top = Terminal;
        Assert.Equal(ErrorCodes.TargetNotAllowed, Run(action)?.Error.Code);
        Assert.Equal(0, _sent);
    }

    [Theory]
    [MemberData(nameof(Actions))]
    public void APointWithoutAWindow_IsNotCompared(string action)
    {
        var looks = 0;
        var windows = new WindowEnumerator();
        var input = new InputSimulator(events => { _sent++; return (uint)events.Length; });
        var tools = new ToolService(_session, windows, new UiaSnapshotBuilder(), new PatternExecutor(input, windows) { TopWindowAt = (_, _) => { looks++; return 0; } }, input,
            new WindowCapture(), _worker) { Foreground = () => Main, WindowUnder = (_, _) => Main, Pause = _ => Assert.Fail("waited") };
        ToolException? error = null;
        try
        {
            _ = action switch
            {
                "click" => tools.Click(null, X, Y, "left", 1, false),
                "scroll" => tools.Scroll(null, X, Y, "down", 1, false),
                _ => tools.Drag(null, X, Y, null, EndX, Y, "left", false)
            };
        }
        catch (ToolException ex)
        {
            error = ex;
        }
        AssertGotToTheInput(error);
        Assert.True(looks > 0);
    }

    [Theory]
    [MemberData(nameof(Actions))]
    public void WithHandle_AWindowThatMoved_GetsNothing(string action)
    {
        using var window = RealMain();
        var ex = Run(action, handle: window.Handle);
        Assert.Equal((ErrorCodes.VisibilityMismatch, "moved", (int)window.Handle), (ex?.Error.Code, ex?.Error.Details!["reason"], ex?.Error.Details!["handle"]));
        Assert.Equal(0, _sent);
    }

    /// <summary>Without <c>handle</c> the same point is refused, because the image showed another window there.</summary>
    [Theory]
    [MemberData(nameof(Actions))]
    public void WithHandle_AnImageOfAnotherWindow_DoesNotStopTheInput(string action)
    {
        using var window = RealMain();
        _position = Seen;
        _session.Views.Add(new ScreenView(Seen, [new(5, 7, Seen)]));
        Assert.Equal("otherWindow", Run(action)?.Error.Details!["reason"]);
        Assert.Equal(0, _sent);
        AssertGotToTheInput(Run(action, handle: window.Handle));
    }

    [Theory]
    [MemberData(nameof(Actions))]
    public void WithHandle_AProtectedWindowThatLeavesInTime_DoesNotStopTheInput(string action)
    {
        using var window = RealMain();
        _position = Seen;
        _top = Terminal;
        _afterPauses = waited => _top = waited >= 100 ? _main : Terminal;
        AssertGotToTheInput(Run(action, handle: window.Handle));
        Assert.Equal(100, _pauses);

        _sent = 0;
        _top = Terminal;
        _afterPauses = _ => { };
        Assert.Equal(ErrorCodes.TargetNotAllowed, Run(action, handle: window.Handle)?.Error.Code);
        Assert.Equal(0, _sent);
    }

    /// <summary>Many controls are windows of their own. The screenshot remembers the top-level window.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AControlInTheWindow_CountsAsTheWindow(bool withHandle)
    {
        using var window = RealMain();
        using var control = new HiddenWindow(HiddenWindow.Child, window.Handle);
        var windows = new WindowEnumerator();
        var input = new InputSimulator(events => { _sent++; return (uint)events.Length; });
        var tools = new ToolService(_session, windows, new UiaSnapshotBuilder(), new PatternExecutor(input, windows) { TopWindowAt = (_, _) => window.Handle },
            input, new WindowCapture(), _worker) { Focus = _ => { }, Foreground = () => window.Handle, WindowUnder = (_, _) => control.Handle, Pause = _ => { } };

        var ex = Assert.Throws<ToolException>(() => tools.Click(null, X, Y, "left", 1, false, handle: withHandle ? (int)control.Handle : null));
        Assert.Equal((true, "moved"), (ex.Error.Details!.GetValueOrDefault("stale"), ex.Error.Details!.GetValueOrDefault("reason")));
        Assert.Equal(0, _sent);
    }

    [Fact]
    public void ADragToARef_IsCheckedAtItsStart()
    {
        _session.RefTable.Add(new RefEntry { Ref = "w1e1", Hwnd = Main, Element = null!, Bbox = new Bbox(EndX, Y, 10, 10), Source = "uia", Patterns = [], SnapshotId = Guid.Empty, Node = null! });

        var ex = Assert.Throws<ToolException>(() => _tools.Drag(null, X, Y, "w1e1", null, null, "left", false));
        Assert.Equal((ErrorCodes.VisibilityMismatch, "moved"), (ex.Error.Code, ex.Error.Details!["reason"]));
        Assert.Equal(0, _sent);
    }

    [Fact]
    public void ADrag_IsCheckedAtItsStartOnly()
    {
        _position = Seen;
        _session.Views.Add(new ScreenView(new(EndX - 10, Y - 10, 20, 20), [new(5, 7, new(600, 100, 200, 200))])); // another window at the end
        AssertGotToTheInput(Run("drag"));
    }

    [Fact]
    public void AProtectedEnd_IsReportedBeforeAnOutdatedStart()
    {
        _topAtEnd = Terminal;
        Assert.Equal(ErrorCodes.TargetNotAllowed, Run("drag")?.Error.Code);
        Assert.Equal((0, 0), (_sent, _pauses));
    }

    [Fact]
    public void AnIncompleteDrag_StaysAnInvalidArgument()
    {
        Assert.Equal(ErrorCodes.InvalidArgument, Run("drag", complete: false)?.Error.Code);
        Assert.Equal((0, 0), (_sent, _pauses));
    }

    /// <summary>A step of a scenario has its points from a file. The same call through execute_tool is checked.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AScenarioStep_IsNotChecked(bool scenarioStep)
    {
        ToolException? error = null;
        try
        {
            await ToolCatalogRegistry.ExecuteToolAsync(_tools, "click", new JsonObject { ["x"] = X, ["y"] = Y }, scenarioStep: scenarioStep);
        }
        catch (ToolException ex)
        {
            error = ex;
        }

        if (scenarioStep)
            AssertGotToTheInput(error);
        else
            Assert.Equal((ErrorCodes.VisibilityMismatch, 0), (error?.Error.Code, _sent));
    }

    [Fact]
    public void AfterALongPause_TheScreenshotsAreForgotten()
    {
        _session.Clear();
        AssertGotToTheInput(Run("click"));
    }
}
