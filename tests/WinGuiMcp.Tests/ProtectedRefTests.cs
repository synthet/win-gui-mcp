using FlaUI.Core.AutomationElements;
using FlaUI.UIA3;
using Interop.UIAutomationClient;
using WinGuiMcp.Action;
using WinGuiMcp.Capture;
using WinGuiMcp.Common;
using WinGuiMcp.Overlay;
using WinGuiMcp.Perception;
using WinGuiMcp.Platform;
using WinGuiMcp.Session;
using WinGuiMcp.Tools;
using ComStub = WinGuiMcp.Tests.RepeatedInputTests.ComStub;

namespace WinGuiMcp.Tests;

/// <summary>
/// wgui-y1xcw: a ref is filed under the window of the snapshot, but its element can be in another one, which is protected.
/// Opens no window and sends no input: the windows are made up, and every call fails as soon as it acts.
/// </summary>
public sealed class ProtectedRefTests : IDisposable
{
    private const nint Outer = 0x1000, Inner = 0x2000;

    private readonly UIA3Automation _automation = new();
    private readonly Recorder _indicator = new();
    private int _asked;

    public ProtectedRefTests() => UiaWarmUp.Once();

    public void Dispose() => _automation.Dispose();

    /// <summary>A mark appears after the check for protected windows and before the action.</summary>
    private sealed class Recorder : IActionIndicator
    {
        public int Marks { get; private set; }
        public void Show(ActionMark mark) => Marks++;
    }

    /// <summary>Both refs are filed under the outer window. The element of w1e1 is in the inner one, that of w1e2 is not.</summary>
    private ToolService Tools(ProtectedWindows protectedWindows)
    {
        long clock = 0;
        var inner = Element();
        var session = new SnapshotSession(new SystemClock());
        session.RefTable.Add(Entry("w1e1", inner));
        session.RefTable.Add(Entry("w1e2", Element()));
        var windows = new WindowEnumerator();
        var input = new InputSimulator(events => (uint)events.Length);
        var executor = new PatternExecutor(input, windows)
        {
            BringToFront = _ => throw new NotSupportedException("the action has started"),
            FocusedElement = () => null,
            HandleOf = e => { _asked++; return ReferenceEquals(e, inner) ? Inner : Outer; }
        };
        return new ToolService(session, windows, new UiaSnapshotBuilder(), executor, input, new WindowCapture(), protectedWindows: protectedWindows, indicator: _indicator)
        {
            WindowArea = _ => new ScreenRect(1, 2, 300, 400),
            Effects = new ActionEffects { Look = () => new DesktopView([Outer], Outer), CheckDesktop = () => { }, NowMs = () => clock, Sleep = ms => clock += ms }
        };
    }

    private AutomationElement Element() =>
        new(new UIA3FrameworkAutomationElement(_automation, ComStub.Create<IUIAutomationElement>((method, _) => throw new NotSupportedException(method))));

    private static RefEntry Entry(string name, AutomationElement element) => new()
    {
        Ref = name, Hwnd = Outer, Element = element, Bbox = new Bbox(10, 20, 30, 40), Source = "uia", Patterns = [], SnapshotId = Guid.Empty, Node = null!
    };

    private static ProtectedWindows Protecting(nint window) =>
        new(new Dictionary<nint, string> { [window] = ProtectedWindows.ReasonConfigured }, [], h => h, _ => "") { Parent = _ => 0 };

    public static TheoryData<string> Actions =>
        ["click", "scroll", "type_text", "set_value", "toggle", "select", "expand", "collapse", "drag from", "drag to"];

    private static void Call(ToolService tools, string action, bool allowSelf = false) => _ = action switch
    {
        "click" => tools.Click("w1e1", null, null, "left", 1, false, allowSelf),
        "scroll" => tools.Scroll("w1e1", null, null, "down", 1, false, allowSelf),
        "type_text" => tools.TypeText("a", "w1e1", false, false, false, allowSelf: allowSelf),
        "set_value" => tools.SetValue("w1e1", "a", false, allowSelf),
        "toggle" => tools.Toggle("w1e1", false, allowSelf),
        "select" => tools.Select("w1e1", false, allowSelf),
        "expand" => tools.Expand("w1e1", false, allowSelf),
        "collapse" => tools.Collapse("w1e1", false, allowSelf),
        "drag from" => tools.Drag("w1e1", null, null, "w1e2", null, null, "left", false, allowSelf),
        "drag to" => tools.Drag("w1e2", null, null, "w1e1", null, null, "left", false, allowSelf),
        _ => throw new ArgumentOutOfRangeException(nameof(action))
    };

    [Theory]
    [MemberData(nameof(Actions))]
    public void AnElementInAProtectedWindow_IsRefused(string action)
    {
        var error = Assert.Throws<ToolException>(() => Call(Tools(Protecting(Inner)), action)).Error;

        Assert.Equal((ErrorCodes.TargetNotAllowed, (int)Inner, 0), (error.Code, (int)error.Details!["protectedHandle"]!, _indicator.Marks));
    }

    [Theory]
    [MemberData(nameof(Actions))]
    public void WithAllowSelf_ItIsNot(string action)
    {
        Record.Exception(() => Call(Tools(Protecting(Inner)), action, allowSelf: true));

        Assert.Equal(1, _indicator.Marks);
    }

    [Theory]
    [MemberData(nameof(Actions))]
    public void WhenAnotherWindowIsProtected_ItIsNot(string action)
    {
        Record.Exception(() => Call(Tools(Protecting(0x3000)), action));

        Assert.Equal(1, _indicator.Marks);
    }

    /// <summary>The question costs calls to the application.</summary>
    [Fact]
    public void WithNothingToProtect_NobodyAsksForTheWindow()
    {
        Record.Exception(() => Call(Tools(ProtectedWindows.None), "click"));

        Assert.Equal((0, 1), (_asked, _indicator.Marks));
    }
}
