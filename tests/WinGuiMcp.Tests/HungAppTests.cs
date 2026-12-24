using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using WinGuiMcp.Action;
using WinGuiMcp.Capture;
using WinGuiMcp.Common;
using WinGuiMcp.Perception;
using WinGuiMcp.Platform;
using WinGuiMcp.Session;
using WinGuiMcp.Tools;

namespace WinGuiMcp.Tests;

/// <summary>
/// wgui-g5fvr: an application that hangs or refuses a call is reported as such, with the windows that may explain it.
/// Uses small windows that never take the focus; sends no input.
/// </summary>
public sealed class HungAppTests
{
    public HungAppTests() => UiaWarmUp.Once();

    private static ToolService Create(UiaDispatcher dispatcher)
    {
        var windows = new WindowEnumerator();
        return new ToolService(new SnapshotSession(new SystemClock()), windows, new UiaSnapshotBuilder(),
            new PatternExecutor(new InputSimulator(), windows), new InputSimulator(), new WindowCapture(), dispatcher);
    }

    private static JsonElement Error(ModelContextProtocol.Protocol.CallToolResult result)
    {
        Assert.True(result.IsError);
        return Assert.IsType<JsonElement>(result.StructuredContent);
    }

    private static JsonElement Details(ToolException error) => JsonSerializer.SerializeToElement(
        JsonNode.Parse(ToolResponse.Serialize(error.Error))!["details"]);

    private static JsonElement Related(JsonElement details, nint handle) =>
        Assert.Single(details.GetProperty("relatedWindows").EnumerateArray(), w => w.GetProperty("handle").GetInt32() == (int)handle);

    /// <summary>The application's second window is listed, and so is a window of another application above the target.</summary>
    private static void AssertExplained(JsonElement details, OtherProcess app, PumpedWindow cover)
    {
        var second = Related(details, app.Handles[1]);
        Assert.Equal(["handle", "title", "processName", "className", "sameApp", "coversTarget"], second.EnumerateObject().Select(p => p.Name));
        Assert.Equal("WinGuiMcp modal test 2", second.GetProperty("title").GetString());
        Assert.Equal("powershell", second.GetProperty("processName").GetString(), ignoreCase: true);
        Assert.True(second.GetProperty("sameApp").GetBoolean());

        var above = Related(details, cover.Handle);
        Assert.False(above.GetProperty("sameApp").GetBoolean());
        Assert.True(above.GetProperty("coversTarget").GetBoolean());

        Assert.DoesNotContain(details.GetProperty("relatedWindows").EnumerateArray(), w => w.GetProperty("handle").GetInt32() == (int)app.Handles[0]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AttachingToAHungWindow_IsATimeoutWithTheWindowsAround(bool throughExecuteTool)
    {
        using var app = new OtherProcess(2);
        using var cover = PumpedWindow.Above();
        using var dispatcher = new UiaDispatcher(); // 15 s, so UIA's own limit for attaching (about 2 s) comes first
        var tools = new Phase1Tools(Create(dispatcher));
        var handle = (int)app.Handles[0];

        var error = Error(throughExecuteTool
            ? await tools.ExecuteTool("snapshot", new JsonObject { ["handle"] = handle })
            : await tools.Snapshot(handle));

        Assert.Equal(ErrorCodes.Timeout, error.GetProperty("code").GetString());
        Assert.False(error.GetProperty("details").TryGetProperty("outcomeUnknown", out _));
        AssertExplained(error.GetProperty("details"), app, cover);
    }

    [Fact]
    public async Task AClosedWindow_IsStillGone()
    {
        var window = PumpedWindow.Above();
        var handle = (int)window.Handle;
        window.Dispose();
        using var dispatcher = new UiaDispatcher();

        var error = Error(await new Phase1Tools(Create(dispatcher)).Snapshot(handle));

        Assert.Equal(ErrorCodes.WindowGone, error.GetProperty("code").GetString());
    }

    [Fact]
    public async Task ACallThatTimesOut_ListsTheWindowsAroundItsTarget()
    {
        using var app = new OtherProcess(2);
        using var cover = PumpedWindow.Above();
        using var dispatcher = new UiaDispatcher(TimeSpan.FromSeconds(1), maxStuckWorkers: 1); // before UIA's own limit
        var tools = new Phase1Tools(Create(dispatcher));

        var first = Error(await tools.Snapshot((int)app.Handles[0])).GetProperty("details");
        Assert.True(first.GetProperty("outcomeUnknown").GetBoolean());
        AssertExplained(first, app, cover);

        // At the limit the error names the window that blocks.
        var second = Error(await tools.Snapshot((int)cover.Handle)).GetProperty("details");
        Assert.True(second.GetProperty("workerUnavailable").GetBoolean());
        var stuck = Assert.Single(second.GetProperty("stuckWindows").EnumerateArray());
        Assert.Equal((int)app.Handles[0], stuck.GetProperty("handle").GetInt32());
        Assert.Equal("WinGuiMcp modal test 1", stuck.GetProperty("title").GetString());
    }

    [Fact]
    public async Task WaitFor_ListsTheWindowsAroundItsTarget()
    {
        using var app = new OtherProcess(2);
        using var cover = PumpedWindow.Above();
        using var dispatcher = new UiaDispatcher();

        var error = await Assert.ThrowsAsync<ToolException>(() =>
            Create(dispatcher).WaitForAsync((int)app.Handles[0], "window-closed", null, 100));

        Assert.Equal(ErrorCodes.Timeout, error.Error.Code);
        AssertExplained(Details(error), app, cover);
    }

    /// <summary>wgui-z02va: no answer does not mean that the element is gone.</summary>
    [Theory]
    [InlineData("element-gone")]
    [InlineData("element-hidden")]
    public async Task WaitingForAnElementToGo_DoesNotSucceedWhenTheWindowHangs(string condition)
    {
        using var app = new OtherProcess(2);
        using var cover = PumpedWindow.Above();
        using var dispatcher = new UiaDispatcher(); // 15 s, so UIA's own limit for attaching (about 2 s) comes first

        var error = await Assert.ThrowsAsync<ToolException>(() =>
            Create(dispatcher).WaitForAsync((int)app.Handles[0], condition, "OK", 100));

        Assert.Equal(ErrorCodes.Timeout, error.Error.Code);
        AssertExplained(Details(error), app, cover);
    }

    [Fact]
    public async Task AnyOtherUiaTimeout_IsATimeoutWithAnUnknownOutcome()
    {
        using var dispatcher = new UiaDispatcher();
        var error = await Assert.ThrowsAsync<ToolException>(() => dispatcher.InvokeAsync<int>(() => throw new TimeoutException("UIA Timeout")));

        Assert.Equal(ErrorCodes.Timeout, error.Error.Code);
        Assert.Equal(true, error.Error.Details!["outcomeUnknown"]);
    }

    [Theory]
    [InlineData("invoke", "click")]
    [InlineData("expand", "expand")]
    [InlineData("expand", "click")]
    [InlineData("state", "click")]
    [InlineData("value", "type")]
    public async Task ACallTheApplicationRefuses_IsInvalidState(string refuses, string action)
    {
        using var window = PumpedWindow.WithProvider(new Provider(refuses));
        using var dispatcher = new UiaDispatcher();
        var service = Create(dispatcher);

        var error = await Assert.ThrowsAsync<ToolException>(() => dispatcher.InvokeAsync(() =>
        {
            var refValue = service.Snapshot((int)window.Handle, "window", "control", includeOffscreen: true).Tree.Ref;
            return action switch
            {
                "click" => service.Click(refValue, null, null, "left", 1, includeSnapshot: false),
                "expand" => service.Expand(refValue, includeSnapshot: false),
                _ => service.TypeText("new", refValue, clearFirst: false, submit: false, includeSnapshot: false, method: "pattern")
            };
        }));

        Assert.True(error.Error.Code == "InvalidState", ToolResponse.Serialize(error.Error));
        Assert.Equal(JsonValueKind.Array, Details(error).GetProperty("relatedWindows").ValueKind);
    }

    [Fact]
    public async Task TypingThatTimesOutInUia_IsNotTriedAgainWithTheKeyboard()
    {
        var provider = new Provider("value-timeout");
        using var window = PumpedWindow.WithProvider(provider);
        using var dispatcher = new UiaDispatcher();
        var service = Create(dispatcher);

        var error = await Assert.ThrowsAsync<ToolException>(() => dispatcher.InvokeAsync(() =>
        {
            var refValue = service.Snapshot((int)window.Handle, "window", "control", includeOffscreen: true).Tree.Ref;
            return service.TypeText("new", refValue, clearFirst: false, submit: false, includeSnapshot: false, method: "auto");
        }));

        Assert.NotEqual(window.Handle, GetForegroundWindow());
        Assert.Equal(1, provider.Writes);
        Assert.Equal(ErrorCodes.Timeout, error.Error.Code);
        Assert.True(Details(error).GetProperty("outcomeUnknown").GetBoolean());
    }

    [Fact]
    public async Task ClosingThatTimesOutInUia_IsNotReportedAsClosedNorSentAgain()
    {
        var provider = new Provider("close-timeout");
        using var window = PumpedWindow.WithProvider(provider);
        using var dispatcher = new UiaDispatcher();
        var service = Create(dispatcher);

        var error = await Assert.ThrowsAsync<ToolException>(() => dispatcher.InvokeAsync(() => service.CloseWindow((int)window.Handle)));

        Assert.Equal(ErrorCodes.Timeout, error.Error.Code);
        Assert.True(Details(error).GetProperty("outcomeUnknown").GetBoolean());
        Assert.Equal(1, provider.Closes);
        // WM_CLOSE would destroy this window.
        Assert.False(SpinWait.SpinUntil(() => !IsWindow(window.Handle), TimeSpan.FromMilliseconds(500)));
    }

    [Fact]
    public async Task ClosingAHungWindow_IsATimeoutThatDidNothing()
    {
        using var app = new OtherProcess(1);
        using var dispatcher = new UiaDispatcher(); // 15 s, so UIA's own limit for attaching (about 2 s) comes first
        var service = Create(dispatcher);

        var error = await Assert.ThrowsAsync<ToolException>(() => dispatcher.InvokeAsync(() => service.CloseWindow((int)app.Handles[0])));

        Assert.Equal(ErrorCodes.Timeout, error.Error.Code);
        Assert.False(Details(error).TryGetProperty("outcomeUnknown", out _));
        Assert.Equal(JsonValueKind.Array, Details(error).GetProperty("relatedWindows").ValueKind);
    }

    [Fact]
    public void SetValue_KeepsARefusalAndDoesNotGoOnAfterATimeout()
    {
        Assert.True(PatternExecutor.TryWrite(() => { }, () => { }, out var refused));
        Assert.Null(refused);

        Assert.False(PatternExecutor.TryWrite(() => { }, () => throw new InvalidOperationException(), out refused));
        Assert.NotNull(refused);

        // A window that cannot take the focus says nothing about the value.
        Assert.False(PatternExecutor.TryWrite(() => throw new InvalidOperationException(), () => { }, out refused));
        Assert.Null(refused);

        Assert.Throws<TimeoutException>(() => PatternExecutor.TryWrite(() => { }, () => throw new TimeoutException(), out _));
    }

    [Fact]
    public async Task WhenOnlyTheSnapshotAfterAnActionFails_TheErrorSaysTheActionWasSent()
    {
        PumpedWindow? window = null;
        using var opened = window = PumpedWindow.WithProvider(new Provider("nothing", onInvoke: () => window!.Destroy()));
        using var dispatcher = new UiaDispatcher();
        var service = Create(dispatcher);

        var error = await Assert.ThrowsAsync<ToolException>(() => dispatcher.InvokeAsync(() =>
        {
            var refValue = service.Snapshot((int)window.Handle, "window", "control", includeOffscreen: true).Tree.Ref;
            return service.Click(refValue, null, null, "left", 1, includeSnapshot: true);
        }));

        Assert.Equal(ErrorCodes.WindowGone, error.Error.Code);
        Assert.True(Details(error).GetProperty("outcomeUnknown").GetBoolean());
        Assert.Contains("carried out", error.Error.Message);
    }

    /// <summary>A window with its own thread that handles messages.</summary>
    private sealed class PumpedWindow : IDisposable
    {
        private const uint WmGetObject = 0x003D, WmQuit = 0x0012, WmClose = 0x0010;
        private const uint NoActivate = 0x08000000, Topmost = 0x00000008, Popup = 0x80000000, Visible = 0x10000000;
        private readonly Thread _thread;
        private readonly WindowProc _proc;
        private nint _previous;
        private uint _threadId;

        public nint Handle { get; private set; }

        /// <summary>Visible, above the windows of <see cref="OtherProcess"/>.</summary>
        public static PumpedWindow Above() => new(NoActivate | Topmost, Popup | Visible, null);

        /// <summary>Hidden, with a UIA provider of its own.</summary>
        public static PumpedWindow WithProvider(Provider provider) => new(NoActivate, Popup, provider);

        private PumpedWindow(uint exStyle, uint style, Provider? provider)
        {
            using var ready = new ManualResetEventSlim();
            _proc = (hwnd, message, wParam, lParam) =>
                message == WmGetObject && (int)lParam == -25 /* UiaRootObjectId */ && provider is not null
                    ? UiaReturnRawElementProvider(hwnd, wParam, lParam, provider)
                    : CallWindowProcW(_previous, hwnd, message, wParam, lParam);
            _thread = new Thread(() =>
            {
                Handle = CreateWindowExW(exStyle, "STATIC", "WinGuiMcp hung app test", style, 50, 290, 140, 80, 0, 0, 0, 0);
                if (provider is not null)
                    provider.Window = Handle;
                _previous = SetWindowLongPtrW(Handle, -4 /* GWLP_WNDPROC */, Marshal.GetFunctionPointerForDelegate(_proc));
                _threadId = GetCurrentThreadId();
                ready.Set();
                while (GetMessageW(out var message, 0, 0, 0) > 0)
                    DispatchMessageW(in message);
                DestroyWindow(Handle);
            }) { IsBackground = true };
            _thread.Start();
            ready.Wait();
            Assert.NotEqual(0, Handle);
        }

        public void Destroy()
        {
            PostMessageW(Handle, WmClose, 0, 0);
            SpinWait.SpinUntil(() => !IsWindow(Handle), TimeSpan.FromSeconds(5));
        }

        public void Dispose()
        {
            PostThreadMessageW(_threadId, WmQuit, 0, 0);
            _thread.Join();
        }
    }

    /// <summary>An element that supports one pattern and refuses the call named by <paramref name="refuses"/>.</summary>
    private sealed class Provider(string refuses, System.Action? onInvoke = null) : IRawElementProviderSimple, IInvokeProvider, IExpandCollapseProvider, IValueProvider, IWindowProvider
    {
        private const int InvokePattern = 10000, ValuePattern = 10002, ExpandCollapsePattern = 10005, WindowPattern = 10009, IsOffscreenProperty = 30022, IsKeyboardFocusableProperty = 30009;

        public nint Window;

        public int ProviderOptions => 2; // server side

        public object? GetPatternProvider(int pattern) => pattern switch
        {
            InvokePattern when refuses is "invoke" or "nothing" => this,
            ExpandCollapsePattern when refuses is "expand" or "state" => this,
            ValuePattern when refuses is "value" or "value-timeout" => this,
            WindowPattern when refuses is "close-timeout" => this,
            _ => null
        };

        // Not focusable, so no test can move the keyboard focus or type, not even when the code under test is wrong.
        public object? GetPropertyValue(int property) => property is IsOffscreenProperty or IsKeyboardFocusableProperty ? false : null;

        public IRawElementProviderSimple HostRawElementProvider
        {
            get
            {
                Marshal.ThrowExceptionForHR(UiaHostProviderFromHwnd(Window, out var host));
                return host;
            }
        }

        public void Invoke()
        {
            if (refuses == "invoke") throw new InvalidOperationException();
            onInvoke?.Invoke();
        }

        public void Expand() => throw new InvalidOperationException();

        public void Collapse() => throw new InvalidOperationException();

        public int Writes;

        public void SetValue(string value)
        {
            Interlocked.Increment(ref Writes);
            throw refuses == "value" ? new InvalidOperationException() : new TimeoutException();
        }

        public int Closes;

        public void Close()
        {
            Interlocked.Increment(ref Closes);
            throw new TimeoutException();
        }

        public void SetVisualState(int state) { }

        public int WaitForInputIdle(int milliseconds) => 1;

        public int CanMaximize => 0;

        public int CanMinimize => 0;

        public int IsModal => 0;

        public int WindowVisualState => 0; // normal

        public int WindowInteractionState => 2; // ready for user interaction

        public int IsTopmost => 0;

        public string Value => "old";

        public int IsReadOnly => 0;

        public int ExpandCollapseState => refuses == "state" ? throw new InvalidOperationException() : 0; // collapsed
    }

    [ComVisible(true), Guid("d6dd68d1-86fd-4332-8666-9abedea2d24c"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IRawElementProviderSimple
    {
        int ProviderOptions { get; }
        [return: MarshalAs(UnmanagedType.IUnknown)] object? GetPatternProvider(int pattern);
        [return: MarshalAs(UnmanagedType.Struct)] object? GetPropertyValue(int property);
        IRawElementProviderSimple HostRawElementProvider { get; }
    }

    [ComVisible(true), Guid("54fcb24b-e18e-47a2-b4d3-eccbe77599a2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IInvokeProvider
    {
        void Invoke();
    }

    [ComVisible(true), Guid("d847d3a5-cab0-4a98-8c32-ecb45c59ad24"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IExpandCollapseProvider
    {
        void Expand();
        void Collapse();
        int ExpandCollapseState { get; }
    }

    [ComVisible(true), Guid("c7935180-6fb3-4201-b174-7df73adbf64a"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IValueProvider
    {
        void SetValue([MarshalAs(UnmanagedType.LPWStr)] string value);
        string Value { [return: MarshalAs(UnmanagedType.BStr)] get; }
        int IsReadOnly { get; }
    }

    [ComVisible(true), Guid("987df77b-db06-4d77-8f8a-86a9c3bb90b9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IWindowProvider
    {
        void SetVisualState(int state);
        void Close();
        int WaitForInputIdle(int milliseconds);
        int CanMaximize { get; }
        int CanMinimize { get; }
        int IsModal { get; }
        int WindowVisualState { get; }
        int WindowInteractionState { get; }
        int IsTopmost { get; }
    }

    private delegate nint WindowProc(nint hwnd, uint message, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct Message { public nint Hwnd; public uint Id; public nint WParam, LParam; public uint Time; public int X, Y; }

    [DllImport("UIAutomationCore.dll")]
    private static extern nint UiaReturnRawElementProvider(nint hwnd, nint wParam, nint lParam, IRawElementProviderSimple provider);

    [DllImport("UIAutomationCore.dll")]
    private static extern int UiaHostProviderFromHwnd(nint hwnd, out IRawElementProviderSimple provider);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowExW(uint exStyle, string className, string title, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(nint hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(nint hwnd);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern nint SetWindowLongPtrW(nint hwnd, int index, nint value);

    [DllImport("user32.dll")]
    private static extern nint CallWindowProcW(nint previous, nint hwnd, uint message, nint wParam, nint lParam);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern bool PostMessageW(nint hwnd, uint message, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern bool PostThreadMessageW(uint threadId, uint message, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern int GetMessageW(out Message message, nint hwnd, uint min, uint max);

    [DllImport("user32.dll")]
    private static extern nint DispatchMessageW(in Message message);
}
