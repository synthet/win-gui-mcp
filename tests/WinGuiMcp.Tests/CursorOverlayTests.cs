using System.Drawing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WinGuiMcp.Action;
using WinGuiMcp.Capture;
using WinGuiMcp.Common;
using WinGuiMcp.Overlay;
using WinGuiMcp.Perception;
using WinGuiMcp.Platform;
using WinGuiMcp.Session;
using WinGuiMcp.Tools;

namespace WinGuiMcp.Tests;

/// <summary>wgui-4j3j8: where and when the virtual cursor is asked to appear, and what it draws. Opens no window and sends no input.</summary>
public class CursorOverlayTests
{
    private const nint Window = 0x1000;
    private static readonly ScreenRect WindowRect = new(5, 6, 700, 500);
    private readonly Recorder _indicator = new();

    private sealed class Recorder : IActionIndicator
    {
        public List<ActionMark> Marks { get; } = [];
        public bool Throws { get; init; }

        public void Show(ActionMark mark)
        {
            Marks.Add(mark);
            if (Throws)
                throw new InvalidOperationException("no display");
        }
    }

    /// <summary>Real tools with two refs. The elements are missing, so a call fails as soon as it acts.</summary>
    private static ToolService Tools(IActionIndicator? indicator, ProtectedWindows? protectedWindows = null)
    {
        long clock = 0;
        var session = new SnapshotSession(new SystemClock());
        session.RefTable.Add(Entry("w1e1", new Bbox(100, 200, 50, 20)));
        session.RefTable.Add(Entry("w1e2", new Bbox(300, 400, 10, 10)));
        session.RefTable.Add(Entry("w1e3", default));
        var windows = new WindowEnumerator { IsDesktop = _ => false };
        var input = new InputSimulator(inputs => (uint)inputs.Length);
        return new ToolService(session, windows, new UiaSnapshotBuilder(), new PatternExecutor(input, windows) { FocusedElement = () => null }, input, new WindowCapture(),
            protectedWindows: protectedWindows, indicator: indicator)
        {
            WindowArea = _ => WindowRect,
            Effects = new ActionEffects { Look = () => new DesktopView([Window], Window), CheckDesktop = () => { }, NowMs = () => clock, Sleep = ms => clock += ms }
        };
    }

    private static RefEntry Entry(string name, Bbox box) => new()
    {
        Ref = name, Hwnd = Window, Element = null!, Bbox = box, Source = "uia", Patterns = [], SnapshotId = Guid.Empty, Node = null!
    };

    public static TheoryData<string> RefTools => ["click", "scroll", "type_text", "set_value", "toggle", "select", "expand", "collapse"];

    private static object Call(ToolService tools, string tool, string target) => tool switch
    {
        "click" => tools.Click(target, null, null, "left", 1, false),
        "scroll" => tools.Scroll(target, null, null, "down", 1, false),
        "type_text" => tools.TypeText("a", target, false, false, false),
        "set_value" => tools.SetValue(target, "a", false),
        "toggle" => tools.Toggle(target, false),
        "select" => tools.Select(target, false),
        "expand" => tools.Expand(target, false),
        "collapse" => tools.Collapse(target, false),
        _ => throw new ArgumentOutOfRangeException(nameof(tool))
    };

    [Theory]
    [MemberData(nameof(RefTools))]
    public void AnActionOnAnElement_MarksItBeforeActing(string tool)
    {
        Assert.ThrowsAny<Exception>(() => Call(Tools(_indicator), tool, "w1e1"));

        Assert.Equal([new ActionMark(new ScreenRect(100, 200, 50, 20), new ScreenPoint(125, 210))], _indicator.Marks);
    }

    [Fact]
    public void AnElementWithoutAPosition_MarksItsWindow()
    {
        Assert.ThrowsAny<Exception>(() => Call(Tools(_indicator), "click", "w1e3"));

        Assert.Equal([new ActionMark(WindowRect, null)], _indicator.Marks);
    }

    [Fact]
    public void AnActionAtAPoint_MarksThePoint()
    {
        Record.Exception(() => Tools(_indicator).Click(null, 30, 40, "left", 1, false));
        Record.Exception(() => Tools(_indicator).Scroll(null, 50, 60, "down", 1, false));

        Assert.Equal([new ActionMark(null, new ScreenPoint(30, 40)), new ActionMark(null, new ScreenPoint(50, 60))], _indicator.Marks);
    }

    [Fact]
    public void ADrag_MarksItsStartAndEnd()
    {
        Record.Exception(() => Tools(_indicator).Drag(null, 1, 2, null, 30, 40, "left", false));
        Record.Exception(() => Tools(_indicator).Drag("w1e1", null, null, "w1e2", null, null, "left", false));

        Assert.Equal(
        [
            new ActionMark(null, new ScreenPoint(1, 2), new ScreenPoint(30, 40)),
            new ActionMark(new ScreenRect(100, 200, 50, 20), new ScreenPoint(125, 210), new ScreenPoint(305, 405))
        ], _indicator.Marks);
    }

    [Theory]
    [InlineData("w1e1", "w1e3")]
    [InlineData("w1e3", "w1e1")]
    public void ADragWithoutAPosition_MarksTheWindow(string source, string target)
    {
        Record.Exception(() => Tools(_indicator).Drag(source, null, null, target, null, null, "left", false));

        Assert.Equal([new ActionMark(WindowRect, null)], _indicator.Marks);
    }

    [Fact]
    public void KeyboardInputWithoutAnElement_MarksTheWindow()
    {
        Record.Exception(() => Tools(_indicator).Hotkey("f12", null, false));
        Record.Exception(() => Tools(_indicator).TypeText("a", null, false, false, false));

        Assert.Equal([new ActionMark(WindowRect, null), new ActionMark(WindowRect, null)], _indicator.Marks);
    }

    [Theory]
    [MemberData(nameof(RefTools))]
    public void ARefusedAction_MarksNothing(string tool)
    {
        var guard = new ProtectedWindows(new Dictionary<nint, string> { [Window] = ProtectedWindows.ReasonHostWindow }, [], h => h, _ => "");

        var ex = Assert.Throws<ToolException>(() => Call(Tools(_indicator, guard), tool, "w1e1"));

        Assert.Equal(ErrorCodes.TargetNotAllowed, ex.Error.Code);
        Assert.Empty(_indicator.Marks);
    }

    [Theory]
    [InlineData("hotkey")]
    [InlineData("press_key")]
    [InlineData("type_text")]
    [InlineData("set_window_state")]
    [InlineData("close_window")]
    public void ARefusedWindow_IsNotMarked(string tool)
    {
        var everyWindow = new ProtectedWindows(new Dictionary<nint, string>(), ["any"], h => h, _ => "any");
        var tools = Tools(_indicator, everyWindow);
        var desktop = (int)NativeMethods.GetDesktopWindow(); // always exists, so the test opens no window

        var ex = Assert.Throws<ToolException>(() => tool switch
        {
            "hotkey" => tools.Hotkey("f12", desktop, false),
            "press_key" => tools.PressKey("f12", desktop),
            "type_text" => tools.TypeText("a", null, false, false, false, handle: desktop),
            "set_window_state" => tools.SetWindowState(desktop, "normal"),
            _ => tools.CloseWindow(desktop)
        });

        Assert.Equal(ErrorCodes.TargetNotAllowed, ex.Error.Code);
        Assert.Empty(_indicator.Marks);
    }

    [Fact]
    public void AnOverlayThatCannotBeShown_LogsOnceAndStaysOff()
    {
        var attempts = 0;
        var log = new LogRecorder();
        using var overlay = new CursorOverlay(log)
        {
            CreateWindow = () =>
            {
                Interlocked.Increment(ref attempts);
                throw new NotSupportedException("no capture exclusion");
            }
        };
        var mark = new ActionMark(null, new ScreenPoint(1, 1));

        overlay.Show(mark);
        Assert.True(log.Written.Wait(TimeSpan.FromSeconds(10)));
        Thread.Sleep(50);
        overlay.Show(mark);
        Thread.Sleep(50);

        Assert.Equal(1, attempts);
        Assert.Equal(["The virtual cursor is not shown: no capture exclusion"], log.Lines);
    }

    private sealed class LogRecorder : ILogger<CursorOverlay>
    {
        public List<string> Lines { get; } = [];
        public ManualResetEventSlim Written { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => true;

        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> format)
        {
            Lines.Add(format(state, exception));
            Written.Set();
        }
    }

    [Fact]
    public void AnIncompleteCall_MarksNothing()
    {
        Assert.Throws<ToolException>(() => Tools(_indicator).Drag("w1e1", null, null, null, null, null, "left", false));
        Assert.Throws<ToolException>(() => Tools(_indicator).Scroll(null, 1, null, "down", 1, false));

        Assert.Empty(_indicator.Marks);
    }

    [Fact]
    public void AFailingIndicator_ChangesNothing()
    {
        var failing = new Recorder { Throws = true };

        Assert.Equal(Outcome(null), Outcome(failing));
        Assert.NotEmpty(failing.Marks);

        static string Outcome(IActionIndicator? indicator)
        {
            try
            {
                return ToolResponse.Serialize(Tools(indicator).Click(null, 30, 40, "left", 1, false));
            }
            catch (ToolException ex)
            {
                return ex.Error.Code; // a session without a desktop
            }
        }
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("0", false)]
    [InlineData("false", false)]
    [InlineData("1", true)]
    [InlineData(" True ", true)]
    [InlineData("on", true)]
    public void TheSwitch_IsOffUnlessSet(string? value, bool on) => Assert.Equal(on, CursorOverlay.IsSwitchedOn(value));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheOverlay_IsRegisteredOnlyWhenSwitchedOn(bool on)
    {
        using var provider = new ServiceCollection().AddWinGuiCore(o => { o.ShowCursor = on; o.WarnIfNotPerMonitorV2 = false; }).BuildServiceProvider();

        Assert.Equal(on, provider.GetService<IActionIndicator>() is CursorOverlay);
        Assert.NotNull(provider.GetRequiredService<ToolService>());
    }

    [Fact]
    public void TheArrow_GlidesToThePointStaysAndFades()
    {
        var motion = new CursorMotion(new ScreenPoint(0, 0), new ActionMark(null, new ScreenPoint(100, 50)));

        Assert.Equal(new CursorPose(new ScreenPoint(0, 0), 255, false), motion.At(0));
        Assert.InRange(motion.At(CursorMotion.GlideMs / 2).Position!.X, 50, 99);
        Assert.Equal(new CursorPose(new ScreenPoint(100, 50), 255, false), motion.At(CursorMotion.GlideMs));
        Assert.InRange(motion.At(CursorMotion.GlideMs + CursorMotion.HoldMs + CursorMotion.FadeMs / 2).Alpha, 100, 155);
        Assert.Equal(new CursorPose(new ScreenPoint(100, 50), 0, true), motion.At(CursorMotion.GlideMs + CursorMotion.HoldMs + CursorMotion.FadeMs));
    }

    [Fact]
    public void TheFirstArrow_AppearsAtThePointAndFollowsADrag()
    {
        var motion = new CursorMotion(null, new ActionMark(null, new ScreenPoint(10, 10), new ScreenPoint(90, 10)));

        Assert.Equal(new ScreenPoint(10, 10), motion.At(0).Position);
        Assert.Equal(new ScreenPoint(90, 10), motion.At(CursorMotion.DragMs).Position);
    }

    [Fact]
    public void AWindowMark_HasNoArrow() =>
        Assert.Null(new CursorMotion(new ScreenPoint(1, 1), new ActionMark(WindowRect, null)).At(0).Position);

    [Fact]
    public void TheOutline_LeavesTheElementUncoveredAndIsCutToTheScreen()
    {
        var screen = new Rectangle(0, 0, 800, 600);

        using (var image = CursorArt.Outline(new Rectangle(100, 100, 60, 30), screen, 1, inside: false, out var bounds)!)
        {
            Assert.Equal(image.Size, bounds.Size);
            Assert.Equal(0, image.GetPixel(130 - bounds.X, 115 - bounds.Y).A);
            Assert.Equal(255, image.GetPixel(130 - bounds.X, 97 - bounds.Y).A);
        }
        using (CursorArt.Outline(new Rectangle(-50, -100000, 200, 200000), screen, 1, inside: false, out var bounds))
            Assert.True(screen.Contains(bounds));
        Assert.Null(CursorArt.Outline(new Rectangle(5000, 5000, 10, 10), screen, 1, inside: false, out _));
    }

    [Fact]
    public void TheOutlineOfAMaximizedWindow_IsVisibleOnAllSides()
    {
        var screen = new Rectangle(0, 0, 800, 600);

        using var image = CursorArt.Outline(screen, screen, 1, inside: true, out var bounds)!;

        foreach (var (x, y) in new[] { (400, 3), (400, 596), (3, 300), (796, 300) })
            Assert.Equal(Color.FromArgb(255, 255, 98, 0), image.GetPixel(x - bounds.X, y - bounds.Y));
        Assert.Equal(0, image.GetPixel(400 - bounds.X, 300 - bounds.Y).A);
    }
}
