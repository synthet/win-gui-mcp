using System.Diagnostics;
using WinGuiMcp.Common;
using WinGuiMcp.Platform;

namespace WinGuiMcp.Action;

public sealed class InputSimulator
{
    /// <summary>
    /// The pause after each typed character. Without one, Windows 11 Notepad mixes up characters that are still waiting and
    /// reads a following shortcut as text. It did so at 5 ms and not at 10 ms. With the usual Windows timer it takes about 30 ms.
    /// </summary>
    internal static readonly TimeSpan KeyPause = TimeSpan.FromMilliseconds(15);

    private readonly Func<NativeMethods.INPUT[], uint> _send;

    public InputSimulator() => _send = inputs =>
        NativeMethods.SendInput((uint)inputs.Length, inputs, System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.INPUT>());

    /// <summary>For tests: <paramref name="send"/> replaces SendInput and returns the number of events sent.</summary>
    internal InputSimulator(Func<NativeMethods.INPUT[], uint> send)
    {
        _send = send;
        CheckTarget = _ => { }; // nothing reaches a window, so the windows of this desktop do not matter
        ButtonsSwapped = () => false; // nor do its mouse settings
        KeyReceiver = () => Foreground();
    }

    /// <summary>Refuses a window that the server may not send input to, such as an elevated one.</summary>
    internal Action<nint> CheckTarget { get; init; } = InputBoundary.ThrowIfBlocked;

    /// <summary>Whether the user has swapped the mouse buttons, as for the left hand. Replaced in tests.</summary>
    internal Func<bool> ButtonsSwapped { get; init; } = () => NativeMethods.GetSystemMetrics(NativeMethods.SM_SWAPBUTTON) != 0;

    /// <summary>Lets the application take the last key. Replaced in tests.</summary>
    internal System.Action Pause { get; init; } = WaitForKeyPause;

    /// <summary>The window that gets the keys. Replaced in tests.</summary>
    internal Func<nint> Foreground { get; init; } = NativeMethods.GetForegroundWindow;

    /// <summary>The window that a mouse event at this point reaches, which can be a child window. Replaced in tests.</summary>
    internal Func<int, int, nint> WindowUnder { get; init; } = (x, y) =>
        NativeMethods.WindowFromPoint(new NativeMethods.POINT { X = x, Y = y }) is not 0 and var window ? window : NativeMethods.GetForegroundWindow();

    /// <summary>The window with the keyboard focus, which can be a child window of the one in the foreground. Replaced in tests.</summary>
    internal Func<nint> KeyReceiver { get; init; } = () =>
    {
        // Thread 0 is the one that gets the keys.
        var info = new NativeMethods.GUITHREADINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.GUITHREADINFO>() };
        return NativeMethods.GetGUIThreadInfo(0, ref info) && info.hwndFocus != 0 ? info.hwndFocus : NativeMethods.GetForegroundWindow();
    };

    [ThreadStatic] private static Action<nint>? _alsoCheck;

    /// <summary>
    /// Runs an action whose input must also pass <paramref name="check"/>, for the exact window that gets it, looked up right
    /// before it is sent. Only for this call: another one runs without it.
    /// </summary>
    internal static T WithCheck<T>(Action<nint> check, Func<T> action)
    {
        var previous = _alsoCheck;
        nint passed = 0;
        _alsoCheck = window =>
        {
            if (window == passed)
                return; // the same one for each character of a text
            check(window);
            passed = window;
        };
        try { return action(); }
        finally { _alsoCheck = previous; }
    }

    private void CheckReceiver(nint window)
    {
        CheckTarget(window);
        _alsoCheck?.Invoke(window);
    }

    /// <summary>Grows with every input sent, so a caller can tell whether a failed call had already acted.</summary>
    internal int SentCount { get; private set; }

    public void ClickAt(int x, int y, string button, int clickCount)
    {
        CheckReceiver(WindowUnder(x, y));
        MoveMouse(x, y);

        var (down, up) = ButtonEvents(button);
        for (var i = 0; i < clickCount; i++)
        {
            try
            {
                if (i > 0)
                    CheckReceiver(WindowUnder(x, y)); // the click before may have opened or closed a window here
                Press(down, up);
            }
            catch (ToolException ex) when (i > 0)
            {
                throw ex.AfterActing();
            }
        }
    }

    public void MoveTo(int x, int y)
    {
        CheckTarget(WindowUnder(x, y));
        MoveMouse(x, y);
    }

    public void Drag(int startX, int startY, int endX, int endY, string button = "left")
    {
        CheckReceiver(WindowUnder(startX, startY));
        _alsoCheck?.Invoke(WindowUnder(endX, endY));

        var (down, up) = ButtonEvents(button);

        MoveMouse(startX, startY);

        // Once the button is down the drag is finished, so a timeout in between cannot leave it pressed.
        Press(down, up, () =>
        {
            const int steps = 10;
            for (var i = 1; i <= steps; i++)
            {
                var curX = startX + (endX - startX) * i / steps;
                var curY = startY + (endY - startY) * i / steps;
                MoveMouse(curX, curY, finishing: true);
                Thread.Sleep(10);
            }
        });
    }

    /// <summary>
    /// Presses a button, runs <paramref name="whileDown"/> and lets the button go. When that breaks off, it still tries to let
    /// the button go, and the error says that the call had already acted.
    /// </summary>
    private void Press(uint down, uint up, System.Action? whileDown = null)
    {
        SendMouse(down);
        try
        {
            whileDown?.Invoke();
            SendMouse(up, finishing: true);
        }
        catch (ToolException ex)
        {
            var hint = "";
            try
            {
                SendMouse(up, finishing: true);
            }
            catch (ToolException)
            {
                hint = " The mouse button may still be held down.";
            }
            throw new ToolException(ex.Error.Code, ex.Error.Message + hint, ex.Error.Details).AfterActing();
        }
    }

    public void ScrollWheel(int x, int y, string direction, int clicks = 3)
    {
        CheckReceiver(WindowUnder(x, y));
        MoveMouse(x, y);

        var normDir = direction.ToLowerInvariant();
        var isHorizontal = normDir is "left" or "right";
        var flag = isHorizontal ? NativeMethods.MOUSEEVENTF_HWHEEL : NativeMethods.MOUSEEVENTF_WHEEL;
        var sign = normDir switch
        {
            "up" or "right" => 1,
            "down" or "left" => -1,
            _ => throw new ToolException(ErrorCodes.InvalidArgument, $"Invalid scroll direction: {direction}. Expected up, down, left, or right.")
        };

        var delta = (uint)(sign * Math.Max(1, clicks) * NativeMethods.WHEEL_DELTA);
        var input = new NativeMethods.INPUT
        {
            Type = NativeMethods.INPUT_MOUSE,
            U = new NativeMethods.InputUnion
            {
                Mouse = new NativeMethods.MOUSEINPUT
                {
                    mouseData = delta,
                    dwFlags = flag
                }
            }
        };
        SendInputs([input]);
    }

    /// <summary>Types with a pause after each character, also after the last one, because Enter or a shortcut may follow.</summary>
    /// <param name="window">The window to type into; by default the one in the foreground now. It is checked before every character: typing stops with <c>FocusFailed</c> once it loses the foreground.</param>
    /// <param name="waitForCharacter">Runs after each character and its pause, to wait until the application has taken it.</param>
    public void TypeUnicode(string text, nint? window = null, Action<char>? waitForCharacter = null)
    {
        CheckTarget(Foreground());

        TypeCharacters(text, window, Foreground, ch =>
        {
            _alsoCheck?.Invoke(KeyReceiver()); // the text may move the focus
            var down = new NativeMethods.INPUT
            {
                Type = NativeMethods.INPUT_KEYBOARD,
                U = new NativeMethods.InputUnion
                {
                    Keyboard = new NativeMethods.KEYBDINPUT
                    {
                        wScan = ch,
                        dwFlags = NativeMethods.KEYEVENTF_UNICODE
                    }
                }
            };
            var up = down;
            up.U.Keyboard.dwFlags = NativeMethods.KEYEVENTF_UNICODE | NativeMethods.KEYEVENTF_KEYUP;
            SendInputs([down, up]);
            Pause();
            waitForCharacter?.Invoke(ch);
        });
    }

    private static void WaitForKeyPause()
    {
        // Thread.Sleep may return early or late, so it only fills the time.
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < KeyPause)
            Thread.Sleep(1);
        UiaCall.ReportProgress(); // a long text is slow, not stuck
    }

    internal static void TypeCharacters(string text, nint? window, Func<nint> foreground, Action<char> send)
    {
        var receiver = window ?? foreground();
        SendEach(text.Length, i =>
        {
            ThrowIfNotInFront(receiver, foreground(), i);
            send(text[i]);
        });
    }

    private static void ThrowIfNotInFront(nint receiver, nint current, int sent)
    {
        if (current == receiver)
            return;

        throw new ToolException(ErrorCodes.FocusFailed, "Another window took the foreground while typing; the rest of the text was not sent.",
            new Dictionary<string, object?>
            {
                ["handle"] = (int)receiver,
                ["sentCount"] = sent,
                ["foregroundHwnd"] = (int)current,
                ["foregroundTitle"] = current == 0 ? string.Empty : WindowEnumerator.GetWindowTitle(current)
            });
    }

    /// <summary>Runs <paramref name="send"/> for 0 to <paramref name="count"/> - 1. An error after the first one says that input was already sent.</summary>
    internal static void SendEach(int count, Action<int> send)
    {
        for (var sent = 0; sent < count; sent++)
        {
            try
            {
                send(sent);
            }
            catch (ToolException ex) when (sent > 0)
            {
                throw ex.AfterActing(sent);
            }
        }
    }

    public void SendHotkey(string keys)
    {
        CheckTarget(Foreground());
        _alsoCheck?.Invoke(KeyReceiver());

        var parts = keys.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
            throw new ToolException(ErrorCodes.InvalidArgument, "keys must specify at least one key.");

        var modifiers = new List<ushort>();
        ushort? key = null;

        foreach (var part in parts)
        {
            if (TryGetModifier(part, out var mod))
            {
                modifiers.Add(mod);
                continue;
            }

            if (key.HasValue)
                throw new ToolException(ErrorCodes.InvalidArgument, $"Invalid hotkey chord: {keys}");

            key = TryGetKey(part);
            if (!key.HasValue)
                throw new ToolException(ErrorCodes.InvalidArgument, $"Unknown key: {part}."
                    + (part.Length == 1 ? " To type a character, use type_text. In a shortcut, name the key as on a US keyboard and without Shift, such as shift+/ instead of ?." : ""));
        }

        if (!key.HasValue)
            throw new ToolException(ErrorCodes.InvalidArgument, $"Invalid hotkey chord: {keys}");

        var inputs = new List<NativeMethods.INPUT>();
        foreach (var mod in modifiers)
            inputs.Add(KeyEvent(mod, keyUp: false));

        inputs.Add(KeyEvent(key.Value, keyUp: false));
        inputs.Add(KeyEvent(key.Value, keyUp: true));

        for (var i = modifiers.Count - 1; i >= 0; i--)
            inputs.Add(KeyEvent(modifiers[i], keyUp: true));

        SendInputs(inputs.ToArray());
    }

    public void SendEnter() => SendHotkey("enter");

    /// <summary>Sends Ctrl+A, only while <paramref name="window"/> holds the foreground.</summary>
    public void SelectAll(nint window)
    {
        ThrowIfNotInFront(window, Foreground(), 0);
        SendHotkey("ctrl+a");
        Pause(); // the text follows
    }

    /// <summary>SendInput means the physical buttons, and Windows swaps them afterwards when the user has asked for that.</summary>
    private (uint Down, uint Up) ButtonEvents(string button) => button switch
    {
        "middle" => (NativeMethods.MOUSEEVENTF_MIDDLEDOWN, NativeMethods.MOUSEEVENTF_MIDDLEUP),
        _ when button == "right" != ButtonsSwapped() => (NativeMethods.MOUSEEVENTF_RIGHTDOWN, NativeMethods.MOUSEEVENTF_RIGHTUP),
        _ => (NativeMethods.MOUSEEVENTF_LEFTDOWN, NativeMethods.MOUSEEVENTF_LEFTUP)
    };

    private void MoveMouse(int x, int y, bool finishing = false)
    {
        var absoluteX = ToAbsolute(x, NativeMethods.GetSystemMetrics(NativeMethods.SM_CXSCREEN));
        var absoluteY = ToAbsolute(y, NativeMethods.GetSystemMetrics(NativeMethods.SM_CYSCREEN));

        SendMouse(NativeMethods.MOUSEEVENTF_MOVE | NativeMethods.MOUSEEVENTF_ABSOLUTE, absoluteX, absoluteY, finishing);
    }

    /// <summary>
    /// The position in the units of SendInput, 65536 to a screen. Windows rounds down on the way back to a pixel, so this
    /// rounds up: rounded down as well, the pointer lands one pixel too far left or up.
    /// </summary>
    internal static int ToAbsolute(int pixel, int screenSize) => (int)Math.Ceiling(pixel * 65536.0 / screenSize);

    private void SendMouse(uint flags, int dx = 0, int dy = 0, bool finishing = false)
    {
        var input = new NativeMethods.INPUT
        {
            Type = NativeMethods.INPUT_MOUSE,
            U = new NativeMethods.InputUnion
            {
                Mouse = new NativeMethods.MOUSEINPUT
                {
                    dx = dx,
                    dy = dy,
                    dwFlags = flags
                }
            }
        };
        SendInputs([input], finishing);
    }

    private static NativeMethods.INPUT KeyEvent(ushort vk, bool keyUp) => new()
    {
        Type = NativeMethods.INPUT_KEYBOARD,
        U = new NativeMethods.InputUnion
        {
            Keyboard = new NativeMethods.KEYBDINPUT
            {
                wVk = vk,
                dwFlags = (keyUp ? NativeMethods.KEYEVENTF_KEYUP : 0) | (IsExtended(vk) ? NativeMethods.KEYEVENTF_EXTENDEDKEY : 0)
            }
        }
    };

    /// <summary>
    /// Page Up, Page Down, End, Home, the arrows, Insert, Delete and Win. The number pad has keys with the same codes as most
    /// of these. Without the flag Windows takes them for those, and Shift with an arrow does not select while NumLock is on.
    /// </summary>
    private static bool IsExtended(ushort vk) => vk is >= 0x21 and <= 0x28 or 0x2D or 0x2E or 0x5B;

    /// <param name="finishing">Completes a mouse gesture that has begun, also when the call was reported as timed out meanwhile.</param>
    private void SendInputs(NativeMethods.INPUT[] inputs, bool finishing = false)
    {
        if (!finishing)
            UiaCall.ThrowIfAbandoned();

        // Re-check the desktop at the injection site. SendInput's return value does not identify UIPI.
        InputBoundary.ThrowIfInteractiveDesktop();

        var sent = (int)_send(inputs);
        if (sent == 0)
            throw new ToolException(ErrorCodes.InternalError, "SendInput failed.");
        SentCount++;
        if (sent >= inputs.Length)
            return;

        var held = KeysLeftDown(inputs.AsSpan(0, sent));
        var released = held.Length == 0 || _send(held) == held.Length;
        throw new ToolException(ErrorCodes.InternalError, $"Windows took only {sent} of {inputs.Length} input events."
            + (released ? "" : " A key may still be held down.")).AfterActing();
    }

    /// <summary>The events that let go of the keys which <paramref name="sent"/> leaves down, the last one first.</summary>
    private static NativeMethods.INPUT[] KeysLeftDown(ReadOnlySpan<NativeMethods.INPUT> sent)
    {
        var held = new List<NativeMethods.INPUT>();
        foreach (var input in sent)
        {
            if (input.Type != NativeMethods.INPUT_KEYBOARD)
                continue;
            var key = input.U.Keyboard;
            if ((key.dwFlags & NativeMethods.KEYEVENTF_KEYUP) == 0)
            {
                var up = input;
                up.U.Keyboard.dwFlags |= NativeMethods.KEYEVENTF_KEYUP;
                held.Insert(0, up);
            }
            else
                held.RemoveAll(h => h.U.Keyboard.wVk == key.wVk && h.U.Keyboard.wScan == key.wScan);
        }
        return [.. held];
    }

    private static bool TryGetModifier(string part, out ushort vk)
    {
        vk = part.ToLowerInvariant() switch
        {
            "ctrl" or "control" => 0x11,
            "alt" => 0x12,
            "shift" => 0x10,
            "win" or "windows" => 0x5B,
            _ => 0
        };
        return vk != 0;
    }

    private static ushort? TryGetKey(string part)
    {
        var normalized = part.ToLowerInvariant();
        return normalized switch
        {
            "enter" or "return" => 0x0D,
            "tab" => 0x09,
            "escape" or "esc" => 0x1B,
            "space" => 0x20,
            "backspace" => 0x08,
            "delete" or "del" => 0x2E,
            "insert" or "ins" => 0x2D,
            "home" => 0x24,
            "end" => 0x23,
            "pageup" or "pgup" => 0x21,
            "pagedown" or "pgdn" => 0x22,
            "left" or "arrowleft" => 0x25,
            "up" or "arrowup" => 0x26,
            "right" or "arrowright" => 0x27,
            "down" or "arrowdown" => 0x28,
            "plus" or "+" or "=" => 0xBB,
            "minus" or "-" => 0xBD,
            "f1" => 0x70,
            "f2" => 0x71,
            "f3" => 0x72,
            "f4" => 0x73,
            "f5" => 0x74,
            "f6" => 0x75,
            "f7" => 0x76,
            "f8" => 0x77,
            "f9" => 0x78,
            "f10" => 0x79,
            "f11" => 0x7A,
            "f12" => 0x7B,
            // Punctuation names the key as on a US keyboard.
            "," => 0xBC,
            "." => 0xBE,
            "/" => 0xBF,
            ";" => 0xBA,
            "'" => 0xDE,
            "[" => 0xDB,
            "]" => 0xDD,
            "\\" => 0xDC,
            "`" => 0xC0,
            // Only letters and digits have their own character as the key code. That of the full stop is Delete.
            [var ch] when char.IsAsciiLetterOrDigit(ch) => char.ToUpperInvariant(ch),
            _ => null
        };
    }
}
