using System.Reflection;
using FlaUI.Core.AutomationElements;
using FlaUI.UIA3;
using Interop.UIAutomationClient;
using WinGuiMcp.Action;
using WinGuiMcp.Common;
using WinGuiMcp.Perception;
using WinGuiMcp.Platform;
using WinGuiMcp.Session;
using WinGuiMcp.Tools;

namespace WinGuiMcp.Tests;

/// <summary>
/// wgui-4sbj9: a fallback does not repeat what was already done, and does not go on after a UIA timeout.
/// Headless: the element is made up, SendInput and the wheel are replaced, and no window is opened or focused.
/// </summary>
public sealed class RepeatedInputTests : IDisposable
{
    private readonly UIA3Automation _automation = new();
    private readonly List<int> _wheel = [];
    private int _sent;

    public RepeatedInputTests() => UiaWarmUp.Once();

    public void Dispose() => _automation.Dispose();

    private PatternExecutor Executor(bool hasFocus = false, Action<int>? wheel = null) =>
        new(new InputSimulator(_ => { _sent++; return 0; }), new WindowEnumerator())
        {
            HasFocus = _ => hasFocus,
            BringToFront = _ => { },
            Wheel = (_, _, _, clicks) => { _wheel.Add(clicks); wheel?.Invoke(clicks); }
        };

    [Theory]
    [InlineData("auto")]
    [InlineData("pattern")]
    [InlineData("keyboard")]
    public void TypeText_StopsWhenFocusingTimesOut(string method)
    {
        var element = new FakeElement { OnFocus = () => throw new TimeoutException() };

        Assert.Throws<TimeoutException>(() => Executor().TypeText(element.Entry(_automation), "new", clearFirst: true, submit: true, method));

        Assert.Equal(1, element.Focused);
        Assert.Empty(element.Written);
        Assert.Equal(0, _sent); // no click to focus it, no keys
    }

    [Fact]
    public void TypeText_StillWritesWhenTheElementRefusesTheFocus()
    {
        var element = new FakeElement { OnFocus = () => throw new InvalidOperationException() };

        var result = Executor().TypeText(element.Entry(_automation), "new", clearFirst: false, submit: false);

        Assert.Equal(1, element.Focused);
        Assert.Equal("ValuePattern", result.Method);
        Assert.Equal(["new"], element.Written);
    }

    [Theory]
    [InlineData("auto")]
    [InlineData("pattern")]
    public void TypeText_WhenOnlyEnterFails_DoesNotWriteAgain(string method)
    {
        var element = new FakeElement();

        var ex = Assert.Throws<ToolException>(() => Executor(hasFocus: true).TypeText(element.Entry(_automation), "new", clearFirst: false, submit: true, method));

        Assert.Equal(["new"], element.Written);
        Assert.InRange(_sent, 0, 1); // Enter; 0 where the session has no input desktop
        Assert.True(ex.Error.Details!["outcomeUnknown"] is true);
    }

    [Theory]
    [InlineData(5, 0, 5)]
    [InlineData(5, 2, 3)]
    [InlineData(5, 4, 1)]
    [InlineData(1, 0, 1)]
    public void Scroll_WhenThePatternFailsPartway_SendsOnlyTheRest(int amount, int worked, int rest)
    {
        var element = new FakeElement();
        element.OnScroll = () => { if (element.Scrolled > worked) throw new InvalidOperationException(); };

        var result = Executor().Scroll(element.Entry(_automation), null, null, "down", amount);

        Assert.Equal("SendInput", result.Method);
        Assert.Equal([rest], _wheel);
    }

    [Fact]
    public void Scroll_ThatThePatternFinishes_SendsNothing()
    {
        var element = new FakeElement();

        Assert.Equal("ScrollPattern", Executor().Scroll(element.Entry(_automation), null, null, "down", 3).Method);

        Assert.Equal(3, element.Scrolled);
        Assert.Empty(_wheel);
    }

    [Fact]
    public void Scroll_ThatTimesOutPartway_SendsNothing()
    {
        var element = new FakeElement();
        element.OnScroll = () => { if (element.Scrolled > 1) throw new TimeoutException(); };

        Assert.Throws<TimeoutException>(() => Executor().Scroll(element.Entry(_automation), null, null, "down", 3));

        Assert.Equal(2, element.Scrolled);
        Assert.Empty(_wheel);
    }

    [Theory]
    [InlineData(2, true)]
    [InlineData(0, false)]
    public void Scroll_WhenTheWheelFailsToo_SaysWhetherItScrolled(int worked, bool acted)
    {
        var element = new FakeElement();
        element.OnScroll = () => { if (element.Scrolled > worked) throw new InvalidOperationException(); };

        var ex = Assert.Throws<ToolException>(() => Executor(wheel: _ => throw new ToolException(ErrorCodes.SecureDesktop, "locked"))
            .Scroll(element.Entry(_automation), null, null, "down", 5));

        Assert.Equal(ErrorCodes.SecureDesktop, ex.Error.Code);
        Assert.Equal(acted, ex.Error.Details?.GetValueOrDefault("outcomeUnknown") is true);
    }

    [Fact]
    public void CloseWindow_ThatTimesOut_FailsAndPostsNothing()
    {
        var posted = 0;

        Assert.Throws<TimeoutException>(() => ToolService.CloseWith(() => throw new TimeoutException(), () => posted++));
        Assert.Throws<ToolException>(() => ToolService.CloseWith(() => throw new ToolException(ErrorCodes.Timeout, "hung"), () => posted++));

        Assert.Equal(0, posted);
    }

    [Theory]
    [InlineData("closes", "WindowPattern", 0)]
    [InlineData("unsupported", "WM_CLOSE", 1)]
    [InlineData("refuses", "WM_CLOSE", 1)]
    public void CloseWindow_PostsACloseOnlyWhenThePatternDidNotClose(string pattern, string method, int posts)
    {
        var posted = 0;

        Assert.Equal(method, ToolService.CloseWith(
            () => pattern == "refuses" ? throw new InvalidOperationException() : pattern == "closes", () => posted++));

        Assert.Equal(posts, posted);
    }

    /// <summary>A focusable element with ValuePattern and ScrollPattern, behind the COM interfaces that FlaUI calls.</summary>
    private sealed class FakeElement
    {
        private const int ValuePattern = 10002, ScrollPattern = 10004, EditControl = 50004, ControlTypeProperty = 30003, KeyboardFocusableProperty = 30009, ValueProperty = 30045, ReadOnlyProperty = 30046;

        public System.Action OnFocus { get; set; } = () => { };
        public System.Action OnScroll { get; set; } = () => { };
        public int Focused { get; private set; }
        public int Scrolled { get; private set; }
        public List<string> Written { get; } = [];

        public RefEntry Entry(UIA3Automation automation)
        {
            var value = ComStub.Create<IUIAutomationValuePattern>((method, args) =>
            {
                if (method != "SetValue") throw new NotSupportedException(method);
                Written.Add((string)args[0]!);
                return null;
            });
            var scroll = ComStub.Create<IUIAutomationScrollPattern>((method, _) =>
            {
                if (method != "Scroll") throw new NotSupportedException(method);
                Scrolled++;
                OnScroll();
                return null;
            });
            var native = ComStub.Create<IUIAutomationElement>((method, args) => method switch
            {
                "SetFocus" => Focus(),
                "GetCurrentPattern" => (int)args[0]! switch { ValuePattern => value, ScrollPattern => scroll, _ => null },
                "GetCurrentPropertyValue" or "GetCurrentPropertyValueEx" => (int)args[0]! switch
                {
                    ControlTypeProperty => EditControl,
                    KeyboardFocusableProperty => true,
                    ReadOnlyProperty => false,
                    ValueProperty => "old",
                    _ => automation.NotSupportedValue // also the window handle, so FlaUI focuses through SetFocus
                },
                _ => throw new NotSupportedException(method)
            });

            // The desktop window: always there, and only its frame is read.
            return new RefEntry
            {
                Ref = "w1e1", Hwnd = GetDesktopWindow(), Bbox = new Bbox(10, 10, 20, 20), Source = "uia", Patterns = [], SnapshotId = Guid.NewGuid(),
                Element = new AutomationElement(new UIA3FrameworkAutomationElement(automation, native)),
                Node = new UemNode { Ref = "w1e1", Source = "uia", Role = "Edit" }
            };
        }

        private object? Focus()
        {
            Focused++;
            OnFocus();
            return null;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern nint GetDesktopWindow();
    }

    /// <summary>Implements a COM interface with one delegate.</summary>
    public class ComStub : DispatchProxy
    {
        private Func<string, object?[], object?> _call = null!;

        public static T Create<T>(Func<string, object?[], object?> call) where T : class
        {
            var stub = Create<T, ComStub>();
            ((ComStub)(object)stub)._call = call;
            return stub;
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args) => _call(method!.Name, args ?? []);
    }
}
