using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using WinGuiMcp.Action;

namespace WinGuiMcp.Tests;

/// <summary>Runs on the build server only: it moves the real pointer and changes settings of the whole desktop.</summary>
public sealed class BuildServerFactAttribute : FactAttribute
{
    public BuildServerFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true")
            Skip = "Uses the real mouse and keyboard, so it runs on the build server only.";
    }
}

/// <summary>What Windows makes of the input that the server sends.</summary>
[Collection("CursorOverlayWindow")]
public sealed class RealInputWindowTests
{
    [BuildServerFact]
    public void ThePointer_LandsOnTheExactPixel()
    {
        int width = GetSystemMetrics(0), height = GetSystemMetrics(1);
        var input = new InputSimulator();
        var wrong = new List<string>();
        var tried = 0;

        foreach (var (x, y) in Enumerable.Range(0, 200).Select(i => (i * (width - 1) / 199, i * (height - 1) / 199))
                     .Concat(Enumerable.Range(width / 2, 50).Select(x => (x, height / 2))))
        {
            input.MoveTo(x, y);
            var at = default(NativePoint);
            // The position can lag behind, so a wrong one counts only when it stays.
            Assert.True(SpinWait.SpinUntil(() => GetCursorPos(out at), 1000));
            if (at.X != x || at.Y != y)
            {
                Thread.Sleep(20);
                GetCursorPos(out at);
            }
            tried++;
            if (at.X != x || at.Y != y)
                wrong.Add($"({x},{y}) became ({at.X},{at.Y})");
        }

        Assert.True(wrong.Count == 0, $"{wrong.Count} of {tried} on {width}x{height}: {string.Join(", ", wrong.Take(8))}");
    }

    /// <summary>With the buttons swapped for a left hand, a left click must still arrive as one.</summary>
    [BuildServerFact]
    public void AClick_ArrivesWithTheAskedButton_WhenTheButtonsAreSwapped()
    {
        using var app = new InputWindow();
        var input = new InputSimulator();
        var (x, y) = app.Centre();
        string Click(string button)
        {
            app.Pressed = null;
            input.ClickAt(x, y, button, 1);
            SpinWait.SpinUntil(() => app.Pressed is not null, 5000);
            return $"{button} arrived as {app.Pressed?.ToString() ?? "nothing"}";
        }

        Assert.Equal("left arrived as Left", Click("left")); // the window gets clicks at all
        var before = SwapMouseButton(true);
        try
        {
            Assert.Equal("left arrived as Left; right arrived as Right", $"{Click("left")}; {Click("right")}");
        }
        finally
        {
            SwapMouseButton(before);
        }
    }

    [BuildServerFact]
    public void ShiftAndAnArrowKey_Select_WithNumLockOn()
    {
        using var app = new InputWindow();
        var input = new InputSimulator();
        FocusByClick(app, input);

        string Selected(string keys, int caret)
        {
            app.On(box => { box.Text = "abc def"; box.Select(caret, 0); return 0; });
            input.SendHotkey(keys);
            SpinWait.SpinUntil(() => app.On(box => box.SelectionLength > 0), 1000);
            return $"{keys} selected '{app.On(box => box.SelectedText)}'";
        }

        var wasOn = app.On(_ => (GetKeyState(NumLock) & 1) != 0);
        try
        {
            SetNumLock(app, true);
            Assert.Equal("shift+home selected 'abc def'; shift+end selected 'abc def'; shift+left selected 'f'",
                $"{Selected("shift+home", 7)}; {Selected("shift+end", 0)}; {Selected("shift+left", 7)}");
        }
        finally
        {
            SetNumLock(app, wasOn);
        }
    }

    /// <summary>The build server has a US keyboard, so each key also types its character.</summary>
    [BuildServerFact]
    public void PunctuationKeys_AreTheOnesNamed()
    {
        using var app = new InputWindow();
        var input = new InputSimulator();
        FocusByClick(app, input);

        app.On(box => { box.Text = "abc def"; box.Select(0, 0); return 0; });
        input.SendHotkey("ctrl+.");
        input.SendHotkey("x"); // arrives after the shortcut
        SpinWait.SpinUntil(() => app.On(box => box.Text.StartsWith('x')), 5000);
        Assert.Equal("xabc def", app.On(box => box.Text));

        app.On(box => { box.Text = ""; return 0; });
        foreach (var key in new[] { ".", ",", "/", ";", "'", "\\", "`", "-", "=", "]", "[", "shift+/" })
            input.SendHotkey(key);
        const string typed = ".,/;'\\`-=][?";
        SpinWait.SpinUntil(() => app.On(box => box.Text.Length) == typed.Length, 5000);
        Assert.Equal(typed, app.On(box => box.Text));
    }

    /// <summary>Clicks into the window. The message says what was in the way when the text box does not get the focus.</summary>
    private static void FocusByClick(InputWindow app, InputSimulator input)
    {
        var before = Front(app);
        var (x, y) = app.Centre();
        var report = "";
        for (var click = 1; click <= 1; click++)
        {
            app.Pressed = null;
            input.ClickAt(x, y, "left", 1);
            if (SpinWait.SpinUntil(() => app.On(box => box.IsKeyboardFocused), 3000))
                return;
            GetCursorPos(out var at);
            var under = GetAncestor(WindowFromPoint(at), 2);
            report += $"\nclick {click}: pressed {app.Pressed ?? "nothing"}, pointer off by {at.X - x},{at.Y - y}, under it {(under == app.Handle ? "own" : Name(under))}, in front before [{before}], now [{Front(app)}], "
                + app.On(box => $"active {Window.GetWindow(box)!.IsActive}, focus {Keyboard.FocusedElement?.GetType().Name ?? "none"}, capture {Mouse.Captured?.GetType().Name ?? "none"}");
        }
        Assert.Fail("The text box did not get the focus." + report);
    }

    private static string Front(InputWindow app) => GetForegroundWindow() == app.Handle ? "own" : Name(GetForegroundWindow());

    private static string Name(nint window)
    {
        var name = new System.Text.StringBuilder(200);
        GetClassNameW(window, name, 200);
        GetWindowThreadProcessId(window, out var process);
        return $"{window} {name} of {process}{(process == Environment.ProcessId ? " (tests)" : "")}";
    }

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(nint window, System.Text.StringBuilder name, int size);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out int process);

    private const int NumLock = 0x90;

    private static void SetNumLock(InputWindow app, bool on)
    {
        if (app.On(_ => (GetKeyState(NumLock) & 1) != 0) == on)
            return;
        keybd_event(NumLock, 0x45, 1, 0);
        keybd_event(NumLock, 0x45, 3, 0);
        Assert.True(SpinWait.SpinUntil(() => app.On(_ => (GetKeyState(NumLock) & 1) != 0) == on, 5000), "NumLock did not change.");
    }

    /// <summary>A window that is all text box and notes which mouse button was pressed.</summary>
    private sealed class InputWindow : IDisposable
    {
        private readonly Thread _thread;
        private Dispatcher? _dispatcher;
        private TextBox? _box;
        private nint _handle;
        private volatile object? _pressed;

        public nint Handle => _handle;

        public object? Pressed { get => _pressed; set => _pressed = value; }

        public InputWindow()
        {
            using var ready = new ManualResetEventSlim();
            _thread = new Thread(() =>
            {
                _box = new TextBox { Text = "abc def", ContextMenu = null };
                var window = new Window { Title = "WinGuiMcp real input", Content = _box, Width = 300, Height = 200, Left = 120, Top = 120, Topmost = true };
                window.PreviewMouseDown += (_, e) => _pressed = e.ChangedButton;
                window.Show();
                _handle = new WindowInteropHelper(window).Handle;
                _dispatcher = Dispatcher.CurrentDispatcher;
                _dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, ready.Set);
                Dispatcher.Run();
            }) { IsBackground = true };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
            Assert.True(ready.Wait(TimeSpan.FromSeconds(20)), "The window did not open.");
        }

        public T On<T>(Func<TextBox, T> read) => _dispatcher!.Invoke(() => read(_box!));

        /// <summary>The middle of the window, where nothing else may lie on top.</summary>
        public (int X, int Y) Centre()
        {
            Assert.True(GetWindowRect(_handle, out var r));
            var point = new NativePoint { X = (r.Left + r.Right) / 2, Y = (r.Top + r.Bottom) / 2 };
            Assert.Equal(_handle, GetAncestor(WindowFromPoint(point), 2));
            return (point.X, point.Y);
        }

        public void Dispose()
        {
            _dispatcher?.InvokeShutdown();
            _thread.Join(TimeSpan.FromSeconds(5));
        }
    }

    private struct NativePoint { public int X, Y; }

    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SwapMouseButton([MarshalAs(UnmanagedType.Bool)] bool swap);

    [DllImport("user32.dll")]
    private static extern short GetKeyState(int key);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte key, byte scan, uint flags, nint extra);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out NativeRect rect);

    [DllImport("user32.dll")]
    private static extern nint WindowFromPoint(NativePoint point);

    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint window, uint flags);
}
