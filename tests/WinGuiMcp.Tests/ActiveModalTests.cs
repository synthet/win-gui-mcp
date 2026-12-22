using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using WinGuiMcp.Common;

namespace WinGuiMcp.Tests;

/// <summary>
/// wgui-fz3uh: get_active_modal lists the application's other visible top-level windows, so a dialog without an owner is
/// found. Uses small windows of its own that never take the focus; sends no input.
/// </summary>
public sealed class ActiveModalTests
{
    private const uint PopupVisible = 0x90000000, Popup = 0x80000000;

    [Fact]
    public void AnotherWindowWithoutAnOwner_IsACandidate()
    {
        using var main = new TestWindow();
        using var dialog = new TestWindow();

        var result = GetActiveModal(main.Handle);

        Assert.True(result.GetProperty("hasModal").GetBoolean());
        Assert.True(result.GetProperty("isMainWindowEnabled").GetBoolean());
        Assert.False(result.TryGetProperty("modalHandle", out _));
        var candidate = Assert.Single(Candidates(result), c => c.GetProperty("handle").GetInt32() == (int)dialog.Handle);
        Assert.Equal(["handle", "title", "className", "owner", "rect"], candidate.EnumerateObject().Select(p => p.Name));
        Assert.Equal(dialog.Title, candidate.GetProperty("title").GetString());
        Assert.Equal("Static", candidate.GetProperty("className").GetString(), ignoreCase: true);
        Assert.Equal(JsonValueKind.Null, candidate.GetProperty("owner").ValueKind);
        Assert.Equal(["x", "y", "width", "height"], candidate.GetProperty("rect").EnumerateObject().Select(p => p.Name));
        Assert.True(candidate.GetProperty("rect").GetProperty("width").GetInt32() > 0);
        Assert.DoesNotContain((int)main.Handle, CandidateHandles(result));
    }

    [Fact]
    public void AnOwnedWindow_NamesItsOwner()
    {
        using var main = new TestWindow();
        using var dialog = new TestWindow(owner: main.Handle);

        var candidate = Assert.Single(Candidates(GetActiveModal(main.Handle)), c => c.GetProperty("handle").GetInt32() == (int)dialog.Handle);
        Assert.Equal((int)main.Handle, candidate.GetProperty("owner").GetInt32());
    }

    [Fact]
    public void WindowsTheUserCannotSee_AreNotCandidates()
    {
        using var main = new TestWindow();
        using var hidden = new TestWindow(style: Popup);
        using var empty = new TestWindow(width: 0);
        using var minimized = new TestWindow();
        ShowWindow(minimized.Handle, 7 /* SW_SHOWMINNOACTIVE */);
        using var cloaked = new TestWindow();
        var on = 1;
        Assert.Equal(0, DwmSetWindowAttribute(cloaked.Handle, 13 /* DWMWA_CLOAK */, ref on, sizeof(int)));

        var handles = CandidateHandles(GetActiveModal(main.Handle));
        foreach (var window in new[] { hidden, empty, minimized, cloaked })
            Assert.DoesNotContain((int)window.Handle, handles);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, true)]
    public void HasModal_IsTrueOnlyWithAnotherWindow(int windows, bool expected)
    {
        // Its own process, because other tests open windows in this one.
        using var app = new OtherProcess(windows);
        var result = GetActiveModal(app.Handles[0]);

        Assert.Equal(expected, result.GetProperty("hasModal").GetBoolean());
        Assert.Equal(app.Handles.Skip(1).Select(h => (int)h), CandidateHandles(result));
    }

    [Fact]
    public void TheDesktopAndTheTaskbar_AreNotCandidatesOfExplorer()
    {
        var shell = GetShellWindow();
        if (shell == 0)
            return; // no desktop shell in this session

        Assert.DoesNotContain(Candidates(GetActiveModal(shell)),
            c => c.GetProperty("className").GetString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd");
    }

    [Fact]
    public void FramesOfStoreApps_AreNotTheSameAppOnlyBecauseTheyShareAHost()
    {
        TestWindow.RegisterFrameClass();
        using var one = new TestWindow(className: TestWindow.FrameClass);
        using var other = new TestWindow(className: TestWindow.FrameClass);

        Assert.DoesNotContain((int)other.Handle, CandidateHandles(GetActiveModal(one.Handle)));
    }

    private static JsonElement GetActiveModal(nint handle)
    {
        using var tools = TestServiceFactoryExtensions.CreateDisposable();
        using var doc = JsonDocument.Parse(ToolResponse.Serialize(tools.Service.GetActiveModal((int)handle)));
        return doc.RootElement.Clone();
    }

    private static List<JsonElement> Candidates(JsonElement result) => result.GetProperty("candidates").EnumerateArray().ToList();

    private static List<int> CandidateHandles(JsonElement result) => Candidates(result).Select(c => c.GetProperty("handle").GetInt32()).ToList();

    private sealed class TestWindow : IDisposable
    {
        public const string FrameClass = "ApplicationFrameWindow";

        public string Title { get; } = "WinGuiMcp modal test " + Guid.NewGuid().ToString("N");
        public nint Handle { get; }

        public TestWindow(string className = "STATIC", uint style = PopupVisible, int width = 120, nint owner = 0)
        {
            const uint noActivate = 0x08000000;
            Handle = CreateWindowExW(noActivate, className, Title, style, 60, 200, width, width == 0 ? 0 : 60, owner, 0, 0, 0);
            Assert.NotEqual(0, Handle);
        }

        public static void RegisterFrameClass()
        {
            var windowClass = new WindowClass
            {
                WndProc = NativeLibrary.GetExport(NativeLibrary.Load("user32.dll"), "DefWindowProcW"), ClassName = FrameClass
            };
            Assert.NotEqual(0, RegisterClassW(ref windowClass));
        }

        public void Dispose() => DestroyWindow(Handle);
    }

    /// <summary>A separate process with <paramref name="windows"/> small windows, shown without activation.</summary>
    private sealed class OtherProcess : IDisposable
    {
        private const string Script = """
            Add-Type -Namespace W -Name U -MemberDefinition '[DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr CreateWindowExW(uint ex, string c, string t, uint s, int x, int y, int w, int h, IntPtr p, IntPtr m, IntPtr i, IntPtr l);'
            1..COUNT | ForEach-Object { [Console]::Out.WriteLine([W.U]::CreateWindowExW(0x08000000, 'STATIC', "WinGuiMcp modal test $_", 2415919104, 60, 300, 120, 60, 0, 0, 0, 0)) }
            [void][Console]::In.Read()
            """;
        private readonly Process _process;

        public IReadOnlyList<nint> Handles { get; }

        public OtherProcess(int windows)
        {
            var script = Script.Replace("COUNT", windows.ToString());
            _process = Process.Start(new ProcessStartInfo("powershell.exe",
                ["-NoProfile", "-NonInteractive", "-EncodedCommand", Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script))])
            {
                RedirectStandardInput = true, RedirectStandardOutput = true, CreateNoWindow = true
            })!;
            Handles = Enumerable.Range(0, windows).Select(_ => nint.Parse(_process.StandardOutput.ReadLine()!)).ToList();
            Assert.DoesNotContain(0, Handles);
        }

        public void Dispose()
        {
            _process.Kill();
            _process.Dispose();
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowClass
    {
        public uint Style;
        public nint WndProc;
        public int ClassExtra, WindowExtra;
        public nint Instance, Icon, Cursor, Background;
        public string? MenuName;
        public string ClassName;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassW(ref WindowClass windowClass);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowExW(uint exStyle, string className, string title, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(nint hwnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hwnd, int cmd);

    [DllImport("user32.dll")]
    private static extern nint GetShellWindow();

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);
}
