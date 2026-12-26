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

    /// <summary>A character is not a key code: that of the full stop is Delete, and that of [ is the Windows key.</summary>
    [Theory]
    [InlineData(".", 0xBE)]
    [InlineData(",", 0xBC)]
    [InlineData("/", 0xBF)]
    [InlineData(";", 0xBA)]
    [InlineData("'", 0xDE)]
    [InlineData("[", 0xDB)]
    [InlineData("]", 0xDD)]
    [InlineData("\\", 0xDC)]
    [InlineData("`", 0xC0)]
    [InlineData("-", 0xBD)]
    [InlineData("=", 0xBB)]
    [InlineData("a", 0x41)]
    [InlineData("Z", 0x5A)]
    [InlineData("0", 0x30)]
    [InlineData("9", 0x39)]
    public void ASingleCharacter_PressesItsOwnKey(string key, int code)
    {
        var sent = new List<NativeMethods.INPUT>();
        new InputSimulator(inputs => { sent.AddRange(inputs); return (uint)inputs.Length; }) { Foreground = () => 0 }.SendHotkey("ctrl+" + key);

        Assert.Equal([Ctrl, (ushort)code, (ushort)code, Ctrl], sent.Select(i => i.U.Keyboard.wVk));
        Assert.All(sent, i => Assert.Equal(0u, i.U.Keyboard.dwFlags & ExtendedKey));
    }

    /// <summary>Characters that need Shift, or that a US keyboard does not have, name no key.</summary>
    [Theory]
    [InlineData("?")]
    [InlineData("!")]
    [InlineData("#")]
    [InlineData("$")]
    [InlineData("%")]
    [InlineData("&")]
    [InlineData("(")]
    [InlineData("*")]
    [InlineData(":")]
    [InlineData("\"")]
    [InlineData("_")]
    [InlineData("{")]
    [InlineData("~")]
    [InlineData("é")]
    [InlineData("я")]
    [InlineData("１")] // full-width digit
    public void ACharacterThatNamesNoKey_IsRefused_AndNothingIsSent(string key)
    {
        var input = new InputSimulator(_ => throw new InvalidOperationException("sent")) { Foreground = () => 0 };

        var ex = Assert.Throws<ToolException>(() => input.SendHotkey("ctrl+" + key));

        Assert.Equal(ErrorCodes.InvalidArgument, ex.Error.Code);
        Assert.Contains("type_text", ex.Message);
        Assert.Equal(0, input.SentCount);
    }

    /// <summary>Windows turns the position back into a pixel by rounding down; seen on a real desktop in RealInputWindowTests.</summary>
    [Theory]
    [InlineData(768)]
    [InlineData(1080)]
    [InlineData(1366)]
    [InlineData(1920)]
    [InlineData(2560)]
    [InlineData(3840)]
    public void EveryPixel_SurvivesTheWayThroughTheUnitsOfSendInput(int size)
    {
        var wrong = Enumerable.Range(0, size).Where(p => (long)InputSimulator.ToAbsolute(p, size) * size / 65536 != p);
        Assert.Empty(wrong);
        Assert.InRange(InputSimulator.ToAbsolute(size - 1, size), 0, 65535);
    }

    [Theory]
    [InlineData("left", false, NativeMethods.MOUSEEVENTF_LEFTDOWN, NativeMethods.MOUSEEVENTF_LEFTUP)]
    [InlineData("right", false, NativeMethods.MOUSEEVENTF_RIGHTDOWN, NativeMethods.MOUSEEVENTF_RIGHTUP)]
    [InlineData("middle", false, NativeMethods.MOUSEEVENTF_MIDDLEDOWN, NativeMethods.MOUSEEVENTF_MIDDLEUP)]
    [InlineData("left", true, NativeMethods.MOUSEEVENTF_RIGHTDOWN, NativeMethods.MOUSEEVENTF_RIGHTUP)]
    [InlineData("right", true, NativeMethods.MOUSEEVENTF_LEFTDOWN, NativeMethods.MOUSEEVENTF_LEFTUP)]
    [InlineData("middle", true, NativeMethods.MOUSEEVENTF_MIDDLEDOWN, NativeMethods.MOUSEEVENTF_MIDDLEUP)]
    public void ClickAndDrag_UseTheOtherButton_WhenTheButtonsAreSwapped(string button, bool swapped, uint down, uint up)
    {
        var sent = new List<uint>();
        var input = new InputSimulator(inputs => { sent.AddRange(inputs.Select(i => i.U.Mouse.dwFlags)); return (uint)inputs.Length; }) { ButtonsSwapped = () => swapped };

        input.ClickAt(5, 5, button, 1);
        Assert.Equal([down, up], sent.Where(f => (f & NativeMethods.MOUSEEVENTF_MOVE) == 0));

        sent.Clear();
        input.Drag(5, 5, 9, 9, button);
        Assert.Equal([down, up], sent.Where(f => (f & NativeMethods.MOUSEEVENTF_MOVE) == 0));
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

    /// <summary>A click is move, down, up, down, up; a drag is move, down, ten moves, up. Windows refuses one of the events.</summary>
    [Theory]
    [InlineData("click", 1, false, false)] // the pointer did not move
    [InlineData("click", 2, false, false)] // nothing was pressed
    [InlineData("click", 3, true, true)]   // the button is down
    [InlineData("click", 4, true, false)]  // the first click arrived
    [InlineData("click", 5, true, true)]
    [InlineData("drag", 2, false, false)]
    [InlineData("drag", 3, true, true)]
    [InlineData("drag", 13, true, true)]
    public void AClickOrDragThatBreaksOff_LetsGoOfTheButton_AndSaysWhetherItActed(string tool, int refused, bool acted, bool released)
    {
        var tried = 0;
        var sent = new List<uint>();
        var input = new InputSimulator(inputs =>
        {
            if (++tried == refused)
                return 0;
            sent.AddRange(inputs.Select(i => i.U.Mouse.dwFlags));
            return (uint)inputs.Length;
        });

        var ex = Assert.Throws<ToolException>(() =>
        {
            if (tool == "click")
                input.ClickAt(5, 5, "left", 2);
            else
                input.Drag(5, 5, 9, 9);
        });

        Assert.Equal(ErrorCodes.InternalError, ex.Error.Code);
        Assert.Equal(acted, ex.Error.Details?.GetValueOrDefault("outcomeUnknown") is true);
        Assert.Equal(sent.Count(f => f == NativeMethods.MOUSEEVENTF_LEFTDOWN), sent.Count(f => f == NativeMethods.MOUSEEVENTF_LEFTUP));
        Assert.Equal(refused - (released ? 0 : 1), sent.Count); // nothing more after the release
        Assert.DoesNotContain("held down", ex.Message);
    }

    [Fact]
    public void AButtonThatCannotBeLetGo_IsSaidInTheError()
    {
        var tried = 0;
        var input = new InputSimulator(inputs => ++tried > 2 ? 0u : (uint)inputs.Length);

        var ex = Assert.Throws<ToolException>(() => input.ClickAt(5, 5, "left", 1));

        Assert.Contains("held down", ex.Message);
        Assert.True(ex.Error.Details?.GetValueOrDefault("outcomeUnknown") is true);
        Assert.Equal(4, tried);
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
