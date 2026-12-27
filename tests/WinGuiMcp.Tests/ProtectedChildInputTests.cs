using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using WinGuiMcp.Action;
using WinGuiMcp.Capture;
using WinGuiMcp.Common;
using WinGuiMcp.Perception;
using WinGuiMcp.Platform;
using WinGuiMcp.Session;
using WinGuiMcp.Tools;
using ClassicApp = WinGuiMcp.Tests.SetValueClassicWindowTests.ClassicApp;

namespace WinGuiMcp.Tests;

/// <summary>
/// wgui-9brc4: input for an element that nobody protects can end in a protected window inside it. Build server only: it
/// opens windows and uses the real mouse and keyboard.
/// </summary>
[Collection("CursorOverlayWindow")]
public sealed class ProtectedChildInputTests : IDisposable
{
    private const string List = "raw list", Field = "forms multiline", Combo = "forms combo";

    private readonly SnapshotSession _session = new(new SystemClock());
    private readonly UiaSnapshotBuilder _snapshots = new();

    public void Dispose() => _snapshots.Dispose();

    /// <summary>With allowSelf the same input has to arrive. Otherwise the test would not show that it can.</summary>
    [BuildServerTheory]
    [InlineData("click", false)]
    [InlineData("click", true)]
    [InlineData("type_text", false)]
    [InlineData("type_text", true)]
    [InlineData("type_text by handle", false)]
    [InlineData("type_text by handle", true)]
    [InlineData("press_key", false)]
    [InlineData("press_key", true)]
    [InlineData("hotkey", false)]
    [InlineData("hotkey", true)]
    [InlineData("drag", false)]
    [InlineData("drag", true)]
    [InlineData("scroll", false)]
    [InlineData("scroll", true)]
    public void InputForTheWindowAroundAProtectedOne_IsRefused(string way, bool allowSelf)
    {
        using var app = new ClassicApp("powershell.exe");
        var mouse = way is "click" or "drag" or "scroll";
        var control = mouse ? List : Field;
        var inner = app.Controls[control];
        var tools = Tools(ProtectedWindows.Detect(inner.ToString()));
        if (mouse)
        {
            app.Open(List); // chooses "alpha"
            app.Close(List);
            PutInTheMiddle(inner, app.Window);
        }
        Focus(_snapshots, app, control);
        var window = tools.Snapshot((int)app.Window, "window", "control", includeOffscreen: true).Tree.Ref;

        string outcome;
        try
        {
            _ = way switch
            {
                "click" => tools.Click(window, null, null, "left", 1, false, allowSelf),
                "type_text" => tools.TypeText("x", window, false, false, false, allowSelf: allowSelf),
                "type_text by handle" => tools.TypeText("x", null, false, false, false, allowSelf: allowSelf, handle: (int)app.Window),
                "press_key" => tools.PressKey("x", (int)app.Window, allowSelf: allowSelf),
                "hotkey" => tools.Hotkey("x", (int)app.Window, false, allowSelf),
                "drag" => tools.Drag(window, null, null, window, null, null, "left", false, allowSelf),
                "scroll" => tools.Scroll(window, null, null, "down", 1, false, allowSelf),
                _ => throw new ArgumentOutOfRangeException(nameof(way))
            };
            outcome = "sent";
        }
        catch (ToolException ex) { outcome = ex.Error.Code; }
        var reached = SpinWait.SpinUntil(() => way switch
        {
            "click" or "drag" => SendMessageW(inner, 0x157 /* CB_GETDROPPEDSTATE */, 0, 0) != 0,
            "scroll" => ClassicApp.Shown(inner) != "alpha",
            _ => ClassicApp.Shown(inner) == "x"
        }, TimeSpan.FromSeconds(allowSelf ? 5 : 2));

        Assert.Equal(allowSelf ? "sent; reached" : $"{ErrorCodes.TargetNotAllowed}; not reached", $"{outcome}; {(reached ? "reached" : "not reached")}");
    }

    /// <summary>A window of the protected process inside a window of another application.</summary>
    [BuildServerFact]
    public void AWindowOfAProtectedProcess_IsProtectedInsideAnotherApplication()
    {
        using var inner = new ClassicApp("pwsh.exe", "WinGuiMcp inner window");
        using var outer = new ClassicApp("powershell.exe", "WinGuiMcp outer window");
        inner.Open(List); // chooses "alpha"
        inner.Close(List);
        SetParent(inner.Window, outer.Window);
        Assert.Equal(outer.Window, NativeMethods.GetAncestor(inner.Window, NativeMethods.GA_ROOT));

        Assert.Equal($"{ErrorCodes.TargetNotAllowed}; shows alpha",
            $"{SetValue(Tools(ProtectedWindows.Detect("pwsh")), inner.Window, inner.Controls[List])}; shows {ClassicApp.Shown(inner.Controls[List])}");
        Assert.Contains("pwsh", ProtectedWindows.OpenProcessNames());
        // Not from Detect: that says nothing about the entries when the tests have a host window.
        var (matched, unmatched) = ProtectedWindows.MatchEntries([], ["pwsh"], _ => false, ProtectedWindows.OpenProcessNames());
        Assert.Equal(["pwsh"], matched);
        Assert.DoesNotContain("No open window matches", ProtectedWindows.DescribeGap(hostFound: false, matched, unmatched));
    }

    /// <summary>
    /// The open list is a window of its own that does not name its box, and here the box is inside a window of another
    /// application. Only the box is listed: the name of its process would protect the list too.
    /// </summary>
    [BuildServerTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheOpenListOfAProtectedBox_IsProtectedInsideAnotherApplication(bool allowSelf)
    {
        using var inner = new ClassicApp("pwsh.exe", "WinGuiMcp inner window");
        using var outer = new ClassicApp("powershell.exe", "WinGuiMcp outer window");
        SetParent(inner.Window, outer.Window);
        var box = inner.Controls[List];
        Assert.True(SetCursorPos(1, 1)); // an open list chooses the item under the pointer, also without a click
        var list = inner.Open(List); // chooses "alpha"
        Assert.Equal(outer.Window, NativeMethods.GetAncestor(box, NativeMethods.GA_ROOT));
        Assert.True(NativeMethods.GetWindowRect(list, out var area));
        var line = (int)SendMessageW(box, 0x154 /* CB_GETITEMHEIGHT */, 0, 0);
        var second = new NativeMethods.POINT { X = area.Left + 20, Y = area.Top + 1 + line + line / 2 };
        Assert.Equal(list, NativeMethods.WindowFromPoint(second));

        string outcome;
        try
        {
            Tools(ProtectedWindows.Detect(box.ToString())).Click(null, second.X, second.Y, "left", 1, false, allowSelf);
            outcome = "sent";
        }
        catch (ToolException ex) { outcome = ex.Error.Code; }
        SpinWait.SpinUntil(() => ClassicApp.Shown(box) == "beta", TimeSpan.FromSeconds(allowSelf ? 5 : 1));

        var open = SendMessageW(box, 0x157 /* CB_GETDROPPEDSTATE */, 0, 0) != 0; // a click closes it
        Assert.Equal(allowSelf ? "sent; shows beta, closed" : $"{ErrorCodes.TargetNotAllowed}; shows alpha, open",
            $"{outcome}; shows {ClassicApp.Shown(box)}, {(open ? "open" : "closed")}");
    }

    /// <summary>The field inside a combo box is a window of its own.</summary>
    [BuildServerFact]
    public void AWindowInsideAProtectedChild_IsProtectedToo()
    {
        using var app = new ClassicApp("powershell.exe");
        var combo = app.Controls[Combo];
        app.Open(Combo); // chooses "alpha"
        app.Close(Combo);
        var field = GetWindow(combo, 5 /* GW_CHILD */);
        Assert.NotEqual(0, field);

        Assert.Equal($"{ErrorCodes.TargetNotAllowed}; shows alpha",
            $"{SetValue(Tools(ProtectedWindows.Detect(combo.ToString())), app.Window, field)}; shows {ClassicApp.Shown(combo)}");
    }

    /// <summary>The field is deeper than 64 levels. That was the limit of the search for its window, so the text was not read back.</summary>
    [BuildServerFact]
    public void TextInADeepField_IsReadBack()
    {
        using var ready = new ManualResetEventSlim();
        Dispatcher? dispatcher = null;
        TextBox? box = null;
        nint handle = 0;
        var thread = new Thread(() =>
        {
            box = new TextBox();
            UIElement content = box;
            for (var i = 0; i < 80; i++)
                content = new UserControl { Content = content };
            var window = new Window { Title = "WinGuiMcp deep field", Content = content, Width = 300, Height = 200, Left = 120, Top = 120, Topmost = true };
            window.Show();
            handle = new WindowInteropHelper(window).Handle;
            dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, ready.Set);
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(ready.Wait(TimeSpan.FromSeconds(20)), "The window did not open.");
        try
        {
            new WindowEnumerator().FocusWindow(handle);
            dispatcher!.Invoke(() => box!.Focus());
            Assert.True(SpinWait.SpinUntil(() => dispatcher.Invoke(() => box!.IsKeyboardFocused), 5000), "The text box did not get the focus.");
            var focused = _snapshots.Automation.FocusedElement();
            var walker = _snapshots.Automation.TreeWalkerFactory.GetRawViewWalker();
            var depth = 0;
            for (var e = focused; e is not null && e.Properties.NativeWindowHandle.ValueOrDefault == 0; e = walker.GetParent(e))
                depth++;
            Assert.True(depth > 64, $"The field is only {depth} levels deep.");

            var executor = new PatternExecutor(new InputSimulator(), new WindowEnumerator()) { FocusedElement = () => _snapshots.Automation.FocusedElement() };
            var result = executor.TypeText(null, "hello", clearFirst: false, submit: false, window: handle);

            Assert.Equal(("hello", true), (dispatcher.Invoke(() => box!.Text), result.Verified));
        }
        finally
        {
            dispatcher!.InvokeShutdown();
            thread.Join(TimeSpan.FromSeconds(5));
        }
    }

    private string SetValue(ToolService tools, nint asked, nint control)
    {
        try
        {
            var snapshot = tools.Snapshot((int)asked, "window", "control", includeOffscreen: true);
            if (All(snapshot.Tree).SingleOrDefault(n => HandleOf(n, snapshot) == control) is not { } node)
                return "not in the snapshot";
            tools.SetValue(node.Ref, "beta", includeSnapshot: false);
            return "changed it";
        }
        catch (ToolException ex) { return ex.Error.Code; }
    }

    internal static void PutInTheMiddle(nint control, nint window)
    {
        Assert.True(NativeMethods.GetWindowRect(window, out var frame));
        Assert.True(NativeMethods.GetWindowRect(control, out var box));
        var middle = new NativeMethods.POINT { X = (frame.Left + frame.Right) / 2, Y = (frame.Top + frame.Bottom) / 2 };
        var at = middle;
        ScreenToClient(window, ref at);
        SetWindowPos(control, 0 /* HWND_TOP */, at.X - box.Width / 2, at.Y - box.Height / 2, 0, 0, 1 /* SWP_NOSIZE */);
        Assert.True(SpinWait.SpinUntil(() => NativeMethods.WindowFromPoint(middle) == control, 5000), "The control is not in the middle of the window.");
    }

    internal static void Focus(UiaSnapshotBuilder snapshots, ClassicApp app, string control)
    {
        new WindowEnumerator().FocusWindow(app.Window);
        app.Element(control).Focus();
        Assert.True(SpinWait.SpinUntil(() =>
        {
            Thread.Sleep(100);
            return snapshots.Automation.FocusedElement()?.Properties.NativeWindowHandle.ValueOrDefault == app.Controls[control];
        }, TimeSpan.FromSeconds(10)), $"{control} did not get the focus.");
    }

    private nint HandleOf(UemNode node, SnapshotEnvelope snapshot) =>
        _session.RefTable.Resolve(node.Ref, Guid.Parse(snapshot.SnapshotId)).Element.Properties.NativeWindowHandle.ValueOrDefault;

    private ToolService Tools(ProtectedWindows protectedWindows)
    {
        var windows = new WindowEnumerator();
        var input = new InputSimulator();
        return new ToolService(_session, windows, _snapshots, new PatternExecutor(input, windows), input, new WindowCapture(), protectedWindows: protectedWindows);
    }

    private static IEnumerable<UemNode> All(UemNode node) => (node.Children ?? []).SelectMany(All).Prepend(node);

    [DllImport("user32.dll")]
    private static extern nint SetParent(nint window, nint parent);

    [DllImport("user32.dll")]
    private static extern nint GetWindow(nint window, uint relation);

    [DllImport("user32.dll")]
    private static extern nint SendMessageW(nint window, int message, nint first, nint second);

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern bool ScreenToClient(nint window, ref NativeMethods.POINT point);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
}
