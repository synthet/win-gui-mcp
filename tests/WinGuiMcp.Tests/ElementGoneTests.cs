using System.Runtime.InteropServices;
using System.Text.Json;
using WinGuiMcp.Common;
using WinGuiMcp.Platform;
using WinGuiMcp.Tools;

namespace WinGuiMcp.Tests;

/// <summary>
/// wgui-z02va: element-gone and element-hidden succeed only when a search of the window found nothing on screen.
/// Opens a small window that never takes the focus; sends no input.
/// </summary>
public sealed class ElementGoneTests
{
    public ElementGoneTests() => UiaWarmUp.Once();

    private static async Task<JsonElement> Wait(int handle, string condition, string target, int timeoutMs)
    {
        var result = await new Phase1Tools(TestServiceFactory.Create()).WaitFor(handle, condition, target, timeoutMs: timeoutMs);
        return Assert.IsType<JsonElement>(result.StructuredContent);
    }

    [Theory]
    [InlineData("element-gone")]
    [InlineData("element-hidden")]
    public async Task APartOfTheName_CountsForGoneAsItDoesForExists(string condition)
    {
        using var window = new LabelWindow("Loading 45%");

        Assert.True((await Wait(window.Handle, "element-exists", "Loading", 5000)).GetProperty("ok").GetBoolean());
        var error = await Wait(window.Handle, condition, "Loading", 300);

        Assert.Equal(ErrorCodes.Timeout, error.GetProperty("code").GetString());
        Assert.Contains("Loading 45%", error.GetProperty("message").GetString());
    }

    /// <summary>A short name is part of many others. Once the element itself was seen, only that name counts.</summary>
    [Fact]
    public async Task AnElementThatDisappears_IsGoneAlthoughAnotherNameContainsItsName()
    {
        using var window = new LabelWindow("OK", "Book");

        var wait = Wait(window.Handle, "element-gone", "OK", 15000);
        await Task.Delay(1500);
        Assert.False(wait.IsCompleted);
        window.Hide(0);

        Assert.True((await wait).GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task AWindowThatClosesDuringTheWait_CountsAsGone()
    {
        var window = new LabelWindow("Saving");
        try
        {
            var wait = Wait(window.Handle, "element-gone", "Saving", 15000);
            await Task.Delay(1500);
            Assert.False(wait.IsCompleted);
            window.Dispose();

            Assert.True((await wait).GetProperty("ok").GetBoolean());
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
