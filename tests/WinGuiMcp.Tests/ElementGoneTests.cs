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
/// wgui-z02va: element-gone and element-hidden succeed only when a search of the window found nothing on screen.
/// Opens a small window that never takes the focus; sends no input.
/// </summary>
public sealed class ElementGoneTests : IDisposable
{
    /// <summary>Its own worker: tests that run at the same time can keep the shared one busy, and the wait then starts too late.</summary>
    private readonly UiaDispatcher _worker = new();
    private readonly Phase1Tools _tools;

    public ElementGoneTests()
    {
        UiaWarmUp.Once();
        var windows = new WindowEnumerator();
        _tools = new Phase1Tools(new ToolService(new SnapshotSession(new SystemClock()), windows, new UiaSnapshotBuilder(),
            new PatternExecutor(new InputSimulator(), windows), new InputSimulator(), new WindowCapture(), _worker));
    }

    public void Dispose() => _worker.Dispose();

    private async Task<JsonElement> Wait(int handle, string condition, string target, int timeoutMs)
    {
        var result = await _tools.WaitFor(handle, condition, target, timeoutMs: timeoutMs);
        return Assert.IsType<JsonElement>(result.StructuredContent);
    }

    /// <summary>Starts once the server has seen the element. On a busy PC it could otherwise begin after the change it waits for.</summary>
    private async Task<Task<JsonElement>> StartWaitingForGone(int handle, string target)
    {
        AssertOk(await Wait(handle, "element-exists", target, 15000));
        var wait = Wait(handle, "element-gone", target, 15000);
        await Task.Delay(1500);
        Assert.False(wait.IsCompleted, wait.IsCompleted ? (await wait).GetRawText() : null);
        return wait;
    }

    private static void AssertOk(JsonElement answer) => Assert.True(answer.GetProperty("ok").GetBoolean(), answer.GetRawText());

    /// <summary>A short name is part of many others, so only the exact one counts.</summary>
    [Fact]
    public async Task AnElementThatDisappears_IsGoneAlthoughAnotherNameContainsItsName()
    {
        using var window = new LabelWindow("OK", "Book");

        var wait = await StartWaitingForGone(window.Handle, "OK");
        window.Hide(0);

        AssertOk(await wait);
    }

    [Fact]
    public async Task AWindowThatClosesDuringTheWait_CountsAsGone()
    {
        var window = new LabelWindow("Saving");
        try
        {
            var wait = await StartWaitingForGone(window.Handle, "Saving");
            window.Dispose();

            AssertOk(await wait);
        }
        finally
        {
            window.Dispose();
        }
    }

    [Fact]
    public async Task AHandleThatWasNeverAWindow_IsStillWindowGone()
    {
        Assert.Equal(ErrorCodes.WindowGone, (await Wait(int.MaxValue, "element-gone", "OK", 300)).GetProperty("code").GetString());
    }

    /// <summary>A visible window with one label per text, on a thread of its own that handles messages.</summary>
    private sealed class LabelWindow : IDisposable
    {
        private const uint NoActivate = 0x08000000, Topmost = 0x00000008, Popup = 0x80000000, Child = 0x40000000, Visible = 0x10000000;
        private readonly Thread _thread;
        private readonly nint[] _labels;
        private uint _threadId;

        public int Handle { get; private set; }

        public LabelWindow(params string[] texts)
        {
            _labels = new nint[texts.Length];
            using var ready = new ManualResetEventSlim();
            _thread = new Thread(() =>
            {
                var window = CreateWindowExW(NoActivate | Topmost, "STATIC", "WinGuiMcp element gone test", Popup | Visible, 50, 400, 200, 100, 0, 0, 0, 0);
                for (var i = 0; i < texts.Length; i++)
                    _labels[i] = CreateWindowExW(0, "STATIC", texts[i], Child | Visible, 5, 5 + 25 * i, 150, 20, window, 0, 0, 0);
                _threadId = GetCurrentThreadId();
                Handle = (int)window;
                ready.Set();
                while (GetMessageW(out var message, 0, 0, 0) > 0)
                    DispatchMessageW(in message);
                DestroyWindow(window);
            }) { IsBackground = true };
            _thread.Start();
            ready.Wait();
            Assert.NotEqual(0, Handle);
            Assert.DoesNotContain(0, _labels);
        }

        public void Hide(int label) => ShowWindow(_labels[label], 0);

        public void Dispose()
        {
            PostThreadMessageW(_threadId, 0x0012 /* WM_QUIT */, 0, 0);
            _thread.Join();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Message { public nint Hwnd; public uint Id; public nint WParam, LParam; public uint Time; public int X, Y; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowExW(uint exStyle, string className, string title, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(nint hwnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hwnd, int command);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern bool PostThreadMessageW(uint threadId, uint message, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern int GetMessageW(out Message message, nint hwnd, uint min, uint max);

    [DllImport("user32.dll")]
    private static extern nint DispatchMessageW(in Message message);
}
