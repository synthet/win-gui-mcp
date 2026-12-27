using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using WinGuiMcp.Action;
using WinGuiMcp.Capture;
using WinGuiMcp.Common;
using WinGuiMcp.Perception;
using WinGuiMcp.Platform;
using WinGuiMcp.Session;
using WinGuiMcp.Tools;

namespace WinGuiMcp.Tests;

/// <summary>
/// wgui-51l2n: one provider call that never returns must not take the whole server down. Not beside other tests: the time
/// limits are short.
/// </summary>
[Collection("CursorOverlayWindow")]
public sealed class UiaRecoveryTests : IDisposable
{
    private readonly ManualResetEventSlim _release = new();
    private readonly SnapshotSession _session = new(new SystemClock()) { IsOpen = _ => true }; // the window is made up

    public UiaRecoveryTests() => UiaWarmUp.Once();

    public void Dispose() => _release.Set();

    private (ToolService Service, Phase1Tools Tools) Create(UiaDispatcher dispatcher)
    {
        var windows = new WindowEnumerator();
        var service = new ToolService(_session, windows, new UiaSnapshotBuilder(),
            new PatternExecutor(new InputSimulator(), windows), new InputSimulator(), new WindowCapture(), dispatcher);
        return (service, new Phase1Tools(service));
    }

    /// <summary>A provider call that blocks until the test ends, awaited until the dispatcher gives up on it.</summary>
    private async Task<ToolException> TimeOutOneCall(UiaDispatcher dispatcher) =>
        await Assert.ThrowsAsync<ToolException>(() => dispatcher.InvokeAsync(() => { _release.Wait(); return 1; }));

    private string AddRef()
    {
        var window = _session.RegisterWindow(4242);
        var snapshot = _session.SetSnapshotId(window, Guid.NewGuid());
        var refValue = _session.AllocateElementRef(window);
        _session.RefTable.Add(new RefEntry
        {
            Ref = refValue, Hwnd = 4242, Element = null!, Bbox = new Bbox(0, 0, 10, 10), Source = "uia", Patterns = [],
            SnapshotId = snapshot, Node = new UemNode { Ref = refValue, Source = "uia", Role = "Button", Name = "OK" }
        });
        return refValue;
    }

    [Fact]
    public async Task LaterCall_SucceedsAfterAProviderTimeout()
    {
        using var dispatcher = new UiaDispatcher(TimeSpan.FromMilliseconds(500));
        await TimeOutOneCall(dispatcher);
        Assert.Equal(2, await dispatcher.InvokeAsync(() => 2));
    }

    [Fact]
    public async Task RefsTakenBeforeTheTimeout_AreStale()
    {
        using var dispatcher = new UiaDispatcher(TimeSpan.FromMilliseconds(500));
        var (_, tools) = Create(dispatcher);
        var refValue = AddRef();
        await TimeOutOneCall(dispatcher);

        var result = await tools.GetProperties(refValue);

        var error = Assert.IsType<JsonElement>(result.StructuredContent);
        Assert.Equal(ErrorCodes.ElementNotFound, error.GetProperty("code").GetString());
        Assert.True(error.GetProperty("details").GetProperty("stale").GetBoolean());
        Assert.NotEqual(refValue, AddRef()); // an old ref never names a new element
    }

    [Fact]
    public async Task AHungWindow_DoesNotStopCallsToAnotherWindow()
    {
        // Another process, as for a real application: UIA calls to two windows of one process wait for each other.
        using var hung = new HungProcess();
        using var responsive = new HiddenWindow(pumpsMessages: true);
        using (var warmUp = new UiaDispatcher()) // the first UIA call of a process is slow
            await Create(warmUp).Tools.Snapshot((int)responsive.Handle);
        using var dispatcher = new UiaDispatcher(TimeSpan.FromSeconds(1)); // UIA itself gives up on attaching after 2 s
        var (_, tools) = Create(dispatcher);

        var first = Assert.IsType<JsonElement>((await tools.Snapshot((int)hung.Handle)).StructuredContent);
        Assert.Equal(ErrorCodes.Timeout, first.GetProperty("code").GetString());
        Assert.True(first.GetProperty("details").GetProperty("outcomeUnknown").GetBoolean());

        var second = Assert.IsType<JsonElement>((await tools.Snapshot((int)responsive.Handle)).StructuredContent);
        Assert.True(second.TryGetProperty("tree", out _), second.ToString());
    }

    [Fact]
    public async Task ACallThatReturnsAfterItsTimeout_CanNoLongerAct()
    {
        using var dispatcher = new UiaDispatcher(TimeSpan.FromMilliseconds(500));
        var (service, _) = Create(dispatcher);
        var folder = Directory.CreateTempSubdirectory("wingui-late-").FullName;
        var file = Path.Combine(folder, "late.png");
        using var hiddenWindow = new HiddenWindow();
        var hidden = hiddenWindow.Handle;
        GetCursorPos(out var cursor);
        try
        {
            // Every action here is harmless if the guard is missing: it hits a hidden test window or moves the cursor to where it is.
            var actions = new (string Name, System.Action Act)[]
            {
                ("close_window", () => service.CloseWindow((int)hidden)),
                ("set_window_state", () => service.SetWindowState((int)hidden, "minimize")),
                ("focus_window", () => new WindowEnumerator().FocusWindow(hidden)),
                ("send input", () => new InputSimulator().MoveTo(cursor.X, cursor.Y)),
                ("capture to file", () => new WindowCapture().CaptureToFile(null, new CaptureRegion { X = 0, Y = 0, Width = 1, Height = 1 }, 1.0, file)),
                ("launch_app", () => new WindowEnumerator().LaunchApp(Path.Combine(folder, "missing.exe"), null, null, 0)),
                ("register window", () => _session.RegisterWindow(777)),
                ("new snapshot", () => _session.SetSnapshotId(1, Guid.NewGuid())),
                ("add ref", () => AddRef()),
                ("remember screenshot", () => _session.Views.Add(new ScreenView(new ScreenRect(0, 0, 10, 10), []))),
                ("clear session", _session.Clear)
            };
            var notStopped = new List<string>();
            using var finished = new ManualResetEventSlim();
            await Assert.ThrowsAsync<ToolException>(() => dispatcher.InvokeAsync(() =>
            {
                _release.Wait();
                foreach (var (name, act) in actions)
                {
                    try { act(); notStopped.Add(name); }
                    catch (OperationCanceledException) { }
                    catch (Exception ex) { notStopped.Add($"{name}: {ex.GetType().Name} {ex.Message}"); }
                }
                finished.Set();
                return 1;
            }));

            var fresh = AddRef(); // the new worker's state
            _release.Set();
            Assert.True(finished.Wait(TimeSpan.FromSeconds(20)));

            // A screenshot wraps any failure in CaptureFailed, so for it the missing file is the proof.
            Assert.Equal([], notStopped.Where(n => !n.StartsWith("capture to file: ToolException", StringComparison.Ordinal)));
            Assert.False(File.Exists(file));
            Assert.False(IsWindowVisible(hidden));
            Assert.Null(_session.TryGetWindowIndex(777));
            Assert.Equal(fresh, _session.RefTable.Resolve(fresh, _session.GetCurrentSnapshotId(1)).Ref);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public async Task ACallThatReturnsAfterItsTimeout_CanNoLongerSetAValue()
    {
        using var edit = new HiddenWindow(pumpsMessages: true, className: "EDIT");
        using var warmUp = new UiaDispatcher();
        var (service, _) = Create(warmUp);
        var executor = new PatternExecutor(new InputSimulator(), new WindowEnumerator());
        var entry = await warmUp.InvokeAsync(() =>
        {
            var refValue = service.Snapshot((int)edit.Handle, "window", "control", includeOffscreen: true).Tree.Ref;
            return _session.RefTable.Resolve(refValue, null);
        });

        // Without a timeout the same call does change the text.
        await warmUp.InvokeAsync(() => executor.TypeText(entry, "before", clearFirst: false, submit: false, method: "pattern"));
        Assert.Equal("before", WindowEnumerator.GetWindowTitle(edit.Handle));

        using var dispatcher = new UiaDispatcher(TimeSpan.FromMilliseconds(500));
        using var finished = new ManualResetEventSlim();
        await Assert.ThrowsAsync<ToolException>(() => dispatcher.InvokeAsync(() =>
        {
            _release.Wait();
            try { return executor.TypeText(entry, "late", clearFirst: false, submit: false, method: "pattern"); }
            finally { finished.Set(); }
        }));
        _release.Set();
        Assert.True(finished.Wait(TimeSpan.FromSeconds(10)));
        Assert.Equal("before", WindowEnumerator.GetWindowTitle(edit.Handle));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OsOnlyTools_AnswerWhileAWorkerIsStuck(bool throughExecuteTool)
    {
        using var dispatcher = new UiaDispatcher(TimeSpan.FromSeconds(30));
        var (_, tools) = Create(dispatcher);
        using var entered = new ManualResetEventSlim();
        var stuck = dispatcher.InvokeAsync(() => { entered.Set(); _release.Wait(); return 1; });
        Assert.True(entered.Wait(3000));

        var list = throughExecuteTool ? tools.ExecuteTool("list_windows") : tools.ListWindows();
        var modal = throughExecuteTool
            ? tools.ExecuteTool("get_active_modal", new System.Text.Json.Nodes.JsonObject { ["handle"] = int.MaxValue })
            : tools.GetActiveModal(int.MaxValue);

        Assert.True(Assert.IsType<JsonElement>((await list.WaitAsync(TimeSpan.FromSeconds(10))).StructuredContent).GetProperty("ok").GetBoolean());
        Assert.Equal(ErrorCodes.WindowGone,
            Assert.IsType<JsonElement>((await modal.WaitAsync(TimeSpan.FromSeconds(10))).StructuredContent).GetProperty("code").GetString());
        Assert.False(stuck.IsCompleted);
        _release.Set();
        await stuck;
    }

    /// <summary>A process with a hidden window whose thread never answers, like a hung application.</summary>
    private sealed class HungProcess : IDisposable
    {
        private const string Script = """
            Add-Type -Namespace W -Name U -MemberDefinition '[DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr CreateWindowExW(uint ex, string c, string t, uint s, int x, int y, int w, int h, IntPtr p, IntPtr m, IntPtr i, IntPtr l);'
            [Console]::Out.WriteLine([W.U]::CreateWindowExW(0, 'STATIC', 'WinGuiMcp hung window test', 0, 0, 0, 10, 10, 0, 0, 0, 0))
            [void][Console]::In.Read()
            """;
        private readonly Process _process;

        public nint Handle { get; }

        public HungProcess()
        {
            _process = Process.Start(new ProcessStartInfo("powershell.exe",
                ["-NoProfile", "-NonInteractive", "-EncodedCommand", Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(Script))])
            {
                RedirectStandardInput = true, RedirectStandardOutput = true, CreateNoWindow = true
            })!;
            Handle = nint.Parse(_process.StandardOutput.ReadLine()!);
            Assert.NotEqual(0, Handle);
        }

        public void Dispose()
        {
            _process.Kill();
            _process.Dispose();
        }
    }

    /// <summary>
    /// A window lives only as long as its thread, and a test changes threads at each await, so it gets its own. Unless it
    /// pumps messages, UIA calls to it block like calls to a hung application.
    /// </summary>
    internal sealed class HiddenWindow : IDisposable
    {
        private readonly ManualResetEventSlim _close = new();
        private readonly Thread _thread;
        private uint _threadId;

        public nint Handle { get; private set; }

        public HiddenWindow(bool pumpsMessages = false, string className = "STATIC", nint parent = 0)
        {
            using var ready = new ManualResetEventSlim();
            _thread = new Thread(() =>
            {
                Handle = CreateWindowExW(0, className, "WinGuiMcp late call test", parent == 0 ? 0 : 0x40000000u /* WS_CHILD */, 0, 0, 10, 10, parent, 0, 0, 0);
                _threadId = GetCurrentThreadId();
                ready.Set();
                if (pumpsMessages)
                {
                    while (GetMessageW(out var message, 0, 0, 0) > 0)
                        DispatchMessageW(in message);
                }
                else
                {
                    _close.Wait();
                }
                DestroyWindow(Handle);
            }) { IsBackground = true };
            _thread.Start();
            ready.Wait();
            Assert.NotEqual(0, Handle);
        }

        public void Dispose()
        {
            _close.Set();
            PostThreadMessageW(_threadId, WmQuit, 0, 0);
            _thread.Join();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Message { public nint Hwnd; public uint Id; public nint WParam, LParam; public uint Time; public Point Point; }

    private const uint WmQuit = 0x0012;

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern bool PostThreadMessageW(uint threadId, uint message, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern int GetMessageW(out Message message, nint hwnd, uint min, uint max);

    [DllImport("user32.dll")]
    private static extern nint DispatchMessageW(in Message message);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Point point);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowExW(uint exStyle, string className, string title, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(nint hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint hwnd);
}
