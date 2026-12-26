using FlaUI.UIA3;
using WinGuiMcp.Action;
using WinGuiMcp.Common;
using WinGuiMcp.Platform;
using FakeElement = WinGuiMcp.Tests.RepeatedInputTests.FakeElement;

namespace WinGuiMcp.Tests;

/// <summary>
/// wgui-ge6wv: mouse input for a ref is sent only when the ref's window is on top at that point. Headless: the elements
/// and the window order are made up, SendInput and the wheel are replaced, and no window is opened or focused.
/// </summary>
public sealed class CoveredElementTests : IDisposable
{
    private const nint Cover = 0x7FFFFF01, Popup = 0x7FFFFF02;
    private const int Left = 10, Right = 200; // the fakes are 20 wide

    private readonly UIA3Automation _automation = new();
    private readonly List<string> _log = [];
    private int _sent;

    public CoveredElementTests() => UiaWarmUp.Once();

    public void Dispose() => _automation.Dispose();

    /// <summary>The element at <c>Left</c> is the one that is checked, except for the target of a drag.</summary>
    public static TheoryData<string> Actions => ["click", "double_click", "type_text", "scroll", "drag_from", "drag_to", "drag_from_ref_to_ref", "drag_to_ref_from_ref"];

    /// <summary>Runs an action whose checked element is at the point where <paramref name="top"/> answers; elsewhere its own window is on top.</summary>
    private ToolException? Run(string action, Func<nint> top, Func<nint>? windowOf = null, FakeElement? element = null, Func<nint, bool>? isInPopup = null)
    {
        element ??= new FakeElement { OnScroll = () => throw new InvalidOperationException() }; // so that scroll uses the wheel
        var executor = new PatternExecutor(new InputSimulator(events => { _sent++; return (uint)events.Length; }), new WindowEnumerator())
        {
            HasFocus = _ => false,
            BringToFront = _ => _log.Add("front"),
            Wheel = (_, _, _, _) => _sent++,
            TopWindowAt = (x, _) =>
            {
                _log.Add("look");
                return x == Left + 10 ? top() : FakeElement.Window;
            },
            WindowOf = _ => windowOf?.Invoke() ?? FakeElement.Window,
            IsInPopup = (_, window, _, _) => isInPopup?.Invoke(window) ?? false
        };
        var entry = element.Entry(_automation, Left);
        var other = new FakeElement().Entry(_automation, Right);
        try
        {
            _ = action switch
            {
                "click" => executor.Click(entry, "right", 1),
                "double_click" => executor.Click(entry, "left", 2),
                "type_text" => executor.TypeText(entry, "a", clearFirst: false, submit: false, "keyboard"),
                "scroll" => executor.Scroll(entry, null, null, "down", 1),
                "drag_from" => executor.Drag(entry, null, null, null, 300, 300),
                "drag_to" => executor.Drag(null, 300, 300, entry, null, null),
                "drag_from_ref_to_ref" => executor.Drag(entry, null, null, other, null, null),
                _ => executor.Drag(other, null, null, entry, null, null)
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
    public void ACoveredElement_GetsNoMouseInput(string action)
    {
        var ex = Run(action, () => Cover);

        Assert.Equal(ErrorCodes.VisibilityMismatch, ex?.Error.Code);
        Assert.Contains(((int)Cover).ToString(), ex!.Message);
        Assert.True(ex.Error.Details!.ContainsKey("relatedWindows"));
        Assert.Equal(0, _sent);
    }

    [Theory]
    [MemberData(nameof(Actions))]
    public void APointWithoutAWindow_GetsNoMouseInput(string action)
    {
        Assert.Equal(ErrorCodes.VisibilityMismatch, Run(action, () => 0, windowOf: () => 0)?.Error.Code);
        Assert.Equal(0, _sent);
    }

    [Theory]
    [MemberData(nameof(Actions))]
    public void AnElementOnTop_GetsTheInput(string action) => AssertGotToTheInput(Run(action, () => FakeElement.Window));

    /// <summary>Such as an item of an open drop-down list.</summary>
    [Theory]
    [MemberData(nameof(Actions))]
    public void AnElementInAPopup_GetsTheInput(string action) => AssertGotToTheInput(Run(action, () => Popup, windowOf: () => Popup));

    /// <summary>Such as an item of a WPF drop-down list, which UI Automation lists under the main window.</summary>
    [Theory]
    [MemberData(nameof(Actions))]
    public void AnElementThatAPopupShows_GetsTheInput(string action) => AssertGotToTheInput(Run(action, () => Popup, isInPopup: w => w == Popup));

    /// <summary>The question goes to the application, so it is not repeated while the order settles.</summary>
    [Fact]
    public void AWindowThatStays_IsAskedAboutOnce()
    {
        var asked = 0;
        Assert.Equal(ErrorCodes.VisibilityMismatch, Run("click", () => Cover, isInPopup: _ => { asked++; return false; })?.Error.Code);
        Assert.Equal(1, asked);
    }

    [Theory]
    [MemberData(nameof(Actions))]
    public void AWindowThatGoesAwayAtOnce_DoesNotStopTheInput(string action)
    {
        var looks = 0;
        AssertGotToTheInput(Run(action, () => ++looks == 1 ? Cover : FakeElement.Window));
        Assert.Equal(2, looks);
    }

    [Theory]
    [InlineData("click")]
    [InlineData("type_text")]
    [InlineData("scroll")]
    [InlineData("drag_from")]
    public void TheOrderIsReadAfterTheWindowIsBroughtForward(string action)
    {
        Run(action, () => FakeElement.Window);
        Assert.Equal(["front", "look"], _log);
    }

    [Theory]
    [MemberData(nameof(Actions))]
    public void WhenTheApplicationHangs_NothingIsSent(string action)
    {
        using var dispatcher = new UiaDispatcher();
        var error = Assert.ThrowsAsync<ToolException>(() => dispatcher.InvokeAsync<object>(() =>
            throw (Exception?)Run(action, () => Cover, windowOf: () => throw RepeatedInputTests.UiaTimeout()) ?? new InvalidOperationException("not stopped")))
            .GetAwaiter().GetResult().Error;

        Assert.Equal(ErrorCodes.Timeout, error.Code);
        Assert.Equal(0, _sent);
    }

    [Fact]
    public void ScrollThatIsCoveredPartway_SaysThatItScrolled()
    {
        var element = new FakeElement();
        element.OnScroll = () => { if (element.Scrolled > 1) throw new InvalidOperationException(); };
        var executor = new PatternExecutor(new InputSimulator(inputs => (uint)inputs.Length), new WindowEnumerator())
        {
            BringToFront = _ => { }, Wheel = (_, _, _, _) => _sent++, TopWindowAt = (_, _) => Cover, WindowOf = _ => FakeElement.Window
        };

        var ex = Assert.Throws<ToolException>(() => executor.Scroll(element.Entry(_automation), null, null, "down", 3));

        Assert.Equal(ErrorCodes.VisibilityMismatch, ex.Error.Code);
        Assert.True(ex.Error.Details!["outcomeUnknown"] is true);
        Assert.Equal(0, _sent);
    }
}
