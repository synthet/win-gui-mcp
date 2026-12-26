using WinGuiMcp.Action;
using WinGuiMcp.Common;
using WinGuiMcp.Platform;

namespace WinGuiMcp.Tests;

/// <summary>What the server hands to SendInput. Headless: nothing is sent.</summary>
public sealed class InputEventsTests
{
    private const uint ExtendedKey = 0x0001;
    private const ushort Shift = 0x10, Ctrl = 0x11, End = 0x23;

    /// <summary>Without the flag Windows takes these keys for those of the number pad, which NumLock changes.</summary>
    [Theory]
    [InlineData("left", true)]
    [InlineData("up", true)]
    [InlineData("right", true)]
    [InlineData("down", true)]
    [InlineData("home", true)]
    [InlineData("end", true)]
    [InlineData("pageup", true)]
    [InlineData("pagedown", true)]
    [InlineData("insert", true)]
    [InlineData("delete", true)]
    [InlineData("a", false)]
    [InlineData("enter", false)]
    [InlineData("tab", false)]
    [InlineData("f5", false)]
    public void KeysOutsideTheNumberPad_AreMarkedAsExtended(string key, bool extended)
    {
        var sent = new List<NativeMethods.INPUT>();
        new InputSimulator(inputs => { sent.AddRange(inputs); return (uint)inputs.Length; }) { Foreground = () => 0 }.SendHotkey("shift+" + key);

        Assert.Equal(4, sent.Count);
        Assert.Equal([false, extended, extended, false], sent.Select(i => (i.U.Keyboard.dwFlags & ExtendedKey) != 0));
    }

    [Fact]
    public void TheWindowsKey_IsMarkedAsExtended()
    {
        var sent = new List<NativeMethods.INPUT>();
        new InputSimulator(inputs => { sent.AddRange(inputs); return (uint)inputs.Length; }) { Foreground = () => 0 }.SendHotkey("win+e");
        Assert.Equal([true, false, false, true], sent.Select(i => (i.U.Keyboard.dwFlags & ExtendedKey) != 0));
    }

    /// <summary>Ctrl+Shift+End is six events. Windows takes only the first ones, so the keys that are down must be let go.</summary>
    [Theory]
    [InlineData(1, new[] { Ctrl })]
    [InlineData(2, new[] { Shift, Ctrl })]
    [InlineData(3, new[] { End, Shift, Ctrl })]
    [InlineData(4, new[] { Shift, Ctrl })]
    [InlineData(5, new[] { Ctrl })]
    public void AShortcutThatIsSentInPart_LetsGoOfItsKeys_AndSaysThatItActed(int accepted, ushort[] released)
    {
        var calls = new List<NativeMethods.INPUT[]>();
        var input = new InputSimulator(inputs => { calls.Add(inputs); return calls.Count == 1 ? (uint)accepted : (uint)inputs.Length; }) { Foreground = () => 0 };

        var ex = Assert.Throws<ToolException>(() => input.SendHotkey("ctrl+shift+end"));

        Assert.Equal(ErrorCodes.InternalError, ex.Error.Code);
        Assert.True(ex.Error.Details?.GetValueOrDefault("outcomeUnknown") is true);
        Assert.Equal(1, input.SentCount);
        Assert.Equal(2, calls.Count);
        Assert.Equal(released, calls[1].Select(i => i.U.Keyboard.wVk));
        Assert.All(calls[1], i => Assert.NotEqual(0u, i.U.Keyboard.dwFlags & NativeMethods.KEYEVENTF_KEYUP));
    }

    [Fact]
    public void AShortcutThatIsNotSentAtAll_ReleasesNothing_AndDoesNotSayThatItActed()
    {
        var calls = 0;
        var input = new InputSimulator(_ => { calls++; return 0; }) { Foreground = () => 0 };

        var ex = Assert.Throws<ToolException>(() => input.SendHotkey("ctrl+shift+end"));

        Assert.Equal(ErrorCodes.InternalError, ex.Error.Code);
        Assert.Null(ex.Error.Details?.GetValueOrDefault("outcomeUnknown"));
        Assert.Equal(1, calls);
        Assert.Equal(0, input.SentCount);
    }

    [Fact]
    public void ACharacterThatIsSentInPart_IsLetGo_AndTypingStops()
    {
        var calls = new List<NativeMethods.INPUT[]>();
        var input = new InputSimulator(inputs => { calls.Add(inputs); return 1; }) { Foreground = () => 0, Pause = () => { } };

        var ex = Assert.Throws<ToolException>(() => input.TypeUnicode("ab"));

        Assert.True(ex.Error.Details?.GetValueOrDefault("outcomeUnknown") is true);
        Assert.Equal(2, calls.Count);
        var up = Assert.Single(calls[1]).U.Keyboard;
        Assert.Equal(('a', NativeMethods.KEYEVENTF_UNICODE | NativeMethods.KEYEVENTF_KEYUP), ((char)up.wScan, up.dwFlags));
    }
}
