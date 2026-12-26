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
            TopWindowAt = (_, _) => FakeElement.Window,
            Wheel = (_, _, _, clicks) => { _wheel.Add(clicks); wheel?.Invoke(clicks); }
        };

    [Theory]
    [InlineData("auto")]
    [InlineData("pattern")]
    [InlineData("keyboard")]
    public void TypeText_StopsWhenFocusingTimesOut(string method)
    {
        var element = new FakeElement { OnFocus = () => throw UiaTimeout() };

        AssertTimedOut(() => Executor().TypeText(element.Entry(_automation), "new", clearFirst: true, submit: true, method));

        Assert.Equal(1, element.Focused);
        Assert.Empty(element.Written);
        Assert.Equal(0, _sent); // no click to focus it, no keys
    }

    /// <summary>As a tool call reports it: the outcome is unknown, so a scenario does not repeat it.</summary>
    private static void AssertTimedOut(System.Func<object> call)
    {
        using var dispatcher = new UiaDispatcher();
        var error = Assert.ThrowsAsync<ToolException>(() => dispatcher.InvokeAsync(call)).GetAwaiter().GetResult().Error;
        Assert.Equal(ErrorCodes.Timeout, error.Code);
        Assert.True(error.Details!["outcomeUnknown"] is true);
    }

    /// <summary>With a window handle FlaUI focuses through Win32, which does not time out, so reading the focus is the first call that does.</summary>
    [Fact]
    public void TypeText_StopsWhenReadingTheFocusTimesOut()
    {
        var element = new FakeElement { OnReadFocus = () => throw UiaTimeout() };
        var executor = new PatternExecutor(new InputSimulator(_ => { _sent++; return 0; }), new WindowEnumerator()) { BringToFront = _ => { } };

        AssertTimedOut(() => executor.TypeText(element.Entry(_automation), "new", clearFirst: true, submit: true, "keyboard"));

        Assert.Equal(1, element.Focused);
        Assert.Equal(0, _sent);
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
        element.OnScroll = () => { if (element.Scrolled > 1) throw UiaTimeout(); };

        AssertTimedOut(() => Executor().Scroll(element.Entry(_automation), null, null, "down", 3));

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
    public void CloseWindow_WhenClosingTimesOut_PostsNothing()
    {
        var posted = 0;
        var element = new FakeElement { OnClose = () => throw UiaTimeout() };

        AssertTimedOut(() => ToolService.CloseWith(0, () => element.Entry(_automation).Element, () => posted++));

        Assert.Equal(1, element.Closed);
        Assert.Equal(0, posted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CloseWindow_WhenTheApplicationHangsBefore_PostsNothing(bool attached)
    {
        var posted = 0;
        var element = new FakeElement { OnGetWindowPattern = () => throw UiaTimeout() };

        var ex = Assert.Throws<ToolException>(() => ToolService.CloseWith(0,
            () => attached ? element.Entry(_automation).Element : throw new TimeoutException(), () => posted++));

        Assert.Equal(ErrorCodes.Timeout, ex.Error.Code);
        Assert.False(ex.Error.Details!.ContainsKey("outcomeUnknown")); // nothing was sent
        Assert.Equal(0, posted);
    }

    [Theory]
    [InlineData("closes", "WindowPattern", 0)]
    [InlineData("refuses", "WM_CLOSE", 1)]
    [InlineData("unsupported", "WM_CLOSE", 1)]
    public void CloseWindow_PostsACloseOnlyWhenThePatternDidNotClose(string pattern, string method, int posts)
    {
        var posted = 0;
        var element = new FakeElement { HasWindowPattern = pattern != "unsupported" };
        if (pattern == "refuses")
            element.OnClose = () => throw new InvalidOperationException();

        Assert.Equal(method, ToolService.CloseWith(0, () => element.Entry(_automation).Element, () => posted++));

        Assert.Equal(posts, posted);
    }

    /// <summary>
    /// An error that is not a refusal: the window may be closing, or may ask whether to save. A second request could answer
    /// that question. When the window is gone, it has closed.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CloseWindow_AfterAnotherError_PostsNothing(bool open)
    {
        var posted = 0;
        var element = new FakeElement { OnClose = () => throw new System.Runtime.InteropServices.COMException("", unchecked((int)0x80004005)) };
        string Close() => ToolService.CloseWith(0, () => element.Entry(_automation).Element, () => posted++, _ => open);

        if (open)
            Assert.True(Assert.Throws<ToolException>(Close).Error.Details!["outcomeUnknown"] is true);
        else
            Assert.Equal("WindowPattern", Close());

        Assert.Equal(1, element.Closed);
        Assert.Equal(0, posted);
    }

    /// <summary>For example an elevated window: nothing is sent, whatever the input is.</summary>
    [Theory]
    [InlineData("click")]
    [InlineData("move")]
    [InlineData("drag")]
    [InlineData("wheel")]
    [InlineData("text")]
    [InlineData("hotkey")]
    public void AWindowThatMayNotGetInput_GetsNone(string kind)
    {
        var sent = 0;
        var input = new InputSimulator(events => { sent++; return (uint)events.Length; }) { CheckTarget = _ => throw new ToolException(ErrorCodes.UIPIBlocked, "elevated") };

        var error = Assert.Throws<ToolException>(() =>
        {
            switch (kind)
            {
                case "click": input.ClickAt(5, 5, "left", 1); break;
                case "move": input.MoveTo(5, 5); break;
                case "drag": input.Drag(5, 5, 6, 6); break;
                case "wheel": input.ScrollWheel(5, 5, "down", 1); break;
                case "text": input.TypeUnicode("a"); break;
                default: input.SendHotkey("Ctrl+A"); break;
            }
        });

        Assert.Equal(ErrorCodes.UIPIBlocked, error.Error.Code);
        Assert.Equal(0, sent);
    }

    [Fact]
    public void CloseWindow_AfterAnotherError_WaitsForTheWindowToGo()
    {
        var looks = 0;
        var element = new FakeElement { OnClose = () => throw new System.Runtime.InteropServices.COMException("", unchecked((int)0x80004005)) };

        Assert.Equal("WindowPattern", ToolService.CloseWith(0, () => element.Entry(_automation).Element, () => Assert.Fail("posted"), _ => ++looks < 4));
        Assert.Equal(4, looks);
    }

    /// <summary>What the runtime makes of UIA_E_TIMEOUT when a COM call returns it.</summary>
    internal static Exception UiaTimeout() => System.Runtime.InteropServices.Marshal.GetExceptionForHR(unchecked((int)0x80131505))!;

    /// <summary>A focusable element with ValuePattern, ScrollPattern and WindowPattern, behind the COM interfaces that FlaUI calls.</summary>
    internal sealed class FakeElement
    {
        private const int InvokePattern = 10000, ValuePattern = 10002, RangeValuePattern = 10003, ScrollPattern = 10004, WindowPattern = 10009, TextPattern = 10014, EditControl = 50004, ControlTypeProperty = 30003, NameProperty = 30005, HasFocusProperty = 30008, KeyboardFocusableProperty = 30009, EnabledProperty = 30010, IsPasswordProperty = 30019, OffscreenProperty = 30022, ValueProperty = 30045, ReadOnlyProperty = 30046;

        public System.Action OnFocus { get; set; } = () => { };
        public System.Action OnReadFocus { get; set; } = () => { };
        public System.Action OnScroll { get; set; } = () => { };
        public System.Action OnGetWindowPattern { get; set; } = () => { };
        public System.Action OnClose { get; set; } = () => { };
        public System.Action OnInvoke { get; set; } = () => { };
        /// <summary>Runs once the value is in the field.</summary>
        public System.Action OnWrite { get; set; } = () => { };
        public Func<bool> OnReadIsPassword { get; init; } = () => false;
        public Func<string> OnReadValue { get; init; } = () => "old";
        /// <summary>Set for an element with a TextPattern.</summary>
        public Func<string>? OnReadText { get; init; }
        public string? Name { get; init; }
        public bool HasValuePattern { get; init; } = true;
        public bool HasWindowPattern { get; init; } = true;
        public bool HasInvokePattern { get; init; }
        /// <summary>Set for an element that takes a number too.</summary>
        public System.Action? OnSetNumber { get; init; }
        public int Focused { get; private set; }
        public int Scrolled { get; private set; }
        public int Closed { get; private set; }
        public int Invoked { get; private set; }
        public List<string> Written { get; } = [];

        public RefEntry Entry(UIA3Automation automation, int x = 10)
        {
            var value = ComStub.Create<IUIAutomationValuePattern>((method, args) =>
            {
                if (method != "SetValue") throw new NotSupportedException(method);
                Written.Add((string)args[0]!);
                OnWrite();
                return null;
            });
            var number = ComStub.Create<IUIAutomationRangeValuePattern>((method, _) =>
            {
                if (method != "SetValue") throw new NotSupportedException(method);
                OnSetNumber!();
                return null;
            });
            var invoke = ComStub.Create<IUIAutomationInvokePattern>((method, _) =>
            {
                if (method != "Invoke") throw new NotSupportedException(method);
                Invoked++;
                OnInvoke();
                return null;
            });
            var scroll = ComStub.Create<IUIAutomationScrollPattern>((method, _) =>
            {
                if (method != "Scroll") throw new NotSupportedException(method);
                Scrolled++;
                OnScroll();
                return null;
            });
            var window = ComStub.Create<IUIAutomationWindowPattern>((method, _) =>
            {
                if (method != "Close") throw new NotSupportedException(method);
                Closed++;
                OnClose();
                return null;
            });
            var range = ComStub.Create<IUIAutomationTextRange>((method, _) => method == "GetText" ? OnReadText!() : throw new NotSupportedException(method));
            var text = ComStub.Create<IUIAutomationTextPattern>((method, _) => method == "get_DocumentRange" ? range : throw new NotSupportedException(method));
            var native = ComStub.Create<IUIAutomationElement>((method, args) => method switch
            {
                "SetFocus" => Focus(),
                "GetCurrentPattern" => (int)args[0]! switch { InvokePattern => HasInvokePattern ? invoke : null, RangeValuePattern => OnSetNumber is null ? null : number, ValuePattern => HasValuePattern ? value : null, TextPattern => OnReadText is null ? null : text, ScrollPattern => scroll, WindowPattern => GetWindowPattern(window), _ => null },
                "GetCurrentPropertyValue" or "GetCurrentPropertyValueEx" => (int)args[0]! switch
                {
                    ControlTypeProperty => EditControl,
                    HasFocusProperty => ReadFocus(),
                    KeyboardFocusableProperty => true,
                    EnabledProperty => true,
                    ReadOnlyProperty or OffscreenProperty => false,
                    ValueProperty => OnReadValue(),
                    NameProperty when Name is not null => Name,
                    IsPasswordProperty => OnReadIsPassword(),
                    _ => automation.NotSupportedValue // also the window handle, so FlaUI focuses through SetFocus
                },
                _ => throw new NotSupportedException(method)
            });

            // The desktop window: always there, and only its frame is read.
            return new RefEntry
            {
                Ref = "w1e1", Hwnd = Window, Bbox = new Bbox(x, 10, 20, 20), Source = "uia", Patterns = [], SnapshotId = Guid.NewGuid(),
                Element = new AutomationElement(new UIA3FrameworkAutomationElement(automation, native)),
                Node = new UemNode { Ref = "w1e1", Source = "uia", Role = "Edit" }
            };
        }

        public static nint Window { get; } = GetDesktopWindow();

        private object? GetWindowPattern(object window)
        {
            OnGetWindowPattern();
            return HasWindowPattern ? window : null;
        }

        private object ReadFocus()
        {
            OnReadFocus();
            return false;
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
