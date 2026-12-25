using System.Diagnostics;
using WinGuiMcp.Action;
using WinGuiMcp.Common;
using WinGuiMcp.Platform;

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
        var input = new InputSimulator(_ => { log += "s"; return 1; }) { Foreground = () => Target, Pause = () => log += "p" };

        var result = new PatternExecutor(input, new WindowEnumerator()).TypeText(null, "ab", clearFirst: true, submit: true);

        Assert.Equal("spspsps", log); // Ctrl+A, a, b, Enter
        Assert.True(result.Submitted);
    }

    [Fact]
    public void ThePause_IsNotShorterThanItSays()
    {
        var watch = Stopwatch.StartNew();
        new InputSimulator(_ => 1) { Foreground = () => Target }.TypeUnicode("0123456789");
        Assert.True(watch.Elapsed >= 10 * InputSimulator.KeyPause, $"{watch.ElapsedMilliseconds} ms");
    }

    /// <summary>Typing takes time now, so the user or a dialog can take the foreground in between, also when no window was named.</summary>
    [Fact]
    public void WithoutAWindow_TypingStopsWhenTheForegroundChanges()
    {
        var sent = 0;
        var input = new InputSimulator(_ => { sent++; return 1; }) { Foreground = () => sent < 2 ? Target : Thief, Pause = () => { } };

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
        var input = new InputSimulator(_ => { sent++; return 1; }) { Foreground = () => sent < 2 ? Target : Thief, Pause = () => { } };

        var result = new PatternExecutor(input, new WindowEnumerator()).TypeText(null, "ab", clearFirst: false, submit: true);

        Assert.Equal(2, sent);
        Assert.False(result.Submitted);
    }

    [Fact]
    public async Task ATextThatTakesLongerThanTheCallLimit_IsTypedToTheEnd()
    {
        using var dispatcher = new UiaDispatcher(TimeSpan.FromMilliseconds(500));
        var sent = 0;
        var input = new InputSimulator(_ => { sent++; return 1; }) { Foreground = () => Target };

        await dispatcher.InvokeAsync(() => { input.TypeUnicode(new string('a', 80)); return true; }); // at least 1.2 s

        Assert.Equal(80, sent);
    }
}
