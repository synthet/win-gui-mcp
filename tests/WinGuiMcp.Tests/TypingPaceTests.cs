using System.Diagnostics;
using FlaUI.UIA3;
using WinGuiMcp.Action;
using WinGuiMcp.Capture;
using WinGuiMcp.Common;
using WinGuiMcp.Perception;
using WinGuiMcp.Platform;
using WinGuiMcp.Session;
using WinGuiMcp.Tools;

namespace WinGuiMcp.Tests;

/// <summary>
/// Windows 11 Notepad garbles text that arrives without pauses, so type_text pauses after each character. Headless: SendInput
/// and the foreground window are replaced.
/// </summary>
public sealed class TypingPaceTests
{
    private const nint Target = 0x1000;
    private const nint Thief = 0x2000;

    [Fact]
    public void EveryCharacterAndCtrlA_AreFollowedByAPause()
    {
        var log = "";
        var input = new InputSimulator(events => { log += "s"; return (uint)events.Length; }) { Foreground = () => Target, Pause = () => log += "p" };

        var result = new PatternExecutor(input, new WindowEnumerator()).TypeText(null, "ab", clearFirst: true, submit: true);

        Assert.Equal("spspsps", log); // Ctrl+A, a, b, Enter
        Assert.True(result.Submitted);
    }

    [Fact]
    public void ThePause_IsNotShorterThanItSays()
    {
        var watch = Stopwatch.StartNew();
        new InputSimulator(inputs => (uint)inputs.Length) { Foreground = () => Target }.TypeUnicode("0123456789");
        Assert.True(watch.Elapsed >= 10 * InputSimulator.KeyPause, $"{watch.ElapsedMilliseconds} ms");
    }

    /// <summary>Typing takes time now, so the user or a dialog can take the foreground in between, also when no window was named.</summary>
    [Fact]
    public void WithoutAWindow_TypingStopsWhenTheForegroundChanges()
    {
        var sent = 0;
        var input = new InputSimulator(events => { sent++; return (uint)events.Length; }) { Foreground = () => sent < 2 ? Target : Thief, Pause = () => { } };

        var ex = Assert.Throws<ToolException>(() => input.TypeUnicode("abc"));

        Assert.Equal(ErrorCodes.FocusFailed, ex.Error.Code);
        Assert.Equal(2, sent);
        Assert.Equal(2, ex.Error.Details!["sentCount"]);
        Assert.Equal((int)Target, ex.Error.Details["handle"]);
        Assert.True(ex.Error.Details["outcomeUnknown"] is true);
    }

    [Fact]
    public void Enter_DoesNotGoToAnotherWindowThanTheText()
    {
        var sent = 0;
        var input = new InputSimulator(events => { sent++; return (uint)events.Length; }) { Foreground = () => sent < 2 ? Target : Thief, Pause = () => { } };

        var result = new PatternExecutor(input, new WindowEnumerator()).TypeText(null, "ab", clearFirst: false, submit: true);

        Assert.Equal(2, sent);
        Assert.False(result.Submitted);
    }

    /// <summary>The element had the focus, then another window came up during the pause after Ctrl+A.</summary>
    [Fact]
    public void WithARef_NoTextGoesToAWindowThatCameUpAfterCtrlA()
    {
        UiaWarmUp.Once();
        using var automation = new UIA3Automation();
        var sent = 0;
        var input = new InputSimulator(events => { sent++; return (uint)events.Length; }) { Foreground = () => sent < 1 ? Target : Thief, Pause = () => { } };
        var executor = new PatternExecutor(input, new WindowEnumerator()) { HasFocus = _ => true, BringToFront = _ => { } };

        var ex = Assert.Throws<ToolException>(() =>
            executor.TypeText(new RepeatedInputTests.FakeElement().Entry(automation), "abc", clearFirst: true, submit: true, "keyboard"));

        Assert.Equal(ErrorCodes.FocusFailed, ex.Error.Code);
        Assert.Equal(1, sent); // Ctrl+A only
        Assert.True(ex.Error.Details!["outcomeUnknown"] is true);
    }

    /// <summary>The window that was checked for protection is the one that gets the keys.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WithoutATarget_NothingGoesToAWindowThatWasNotChecked(bool clearFirst)
    {
        var sent = 0;
        var windows = new WindowEnumerator();
        var input = new InputSimulator(events => { sent++; return (uint)events.Length; }) { Foreground = () => Thief, Pause = () => { } };
        var tools = new ToolService(new SnapshotSession(new SystemClock()), windows, new UiaSnapshotBuilder(), new PatternExecutor(input, windows) { FocusedElement = () => null }, input, new WindowCapture())
        {
            Foreground = () => Target
        };

        var ex = Assert.Throws<ToolException>(() => tools.TypeText("abc", null, clearFirst, submit: false, includeSnapshot: false));

        Assert.Equal(ErrorCodes.FocusFailed, ex.Error.Code);
        Assert.Equal(0, sent);
    }

    [Fact]
    public async Task ATextThatTakesLongerThanTheCallLimit_IsTypedToTheEnd()
    {
        using var dispatcher = new UiaDispatcher(TimeSpan.FromMilliseconds(500));
        var sent = 0;
        var input = new InputSimulator(events => { sent++; return (uint)events.Length; }) { Foreground = () => Target };

        await dispatcher.InvokeAsync(() => { input.TypeUnicode(new string('a', 80)); return true; }); // at least 1.2 s

        Assert.Equal(80, sent);
    }
}
