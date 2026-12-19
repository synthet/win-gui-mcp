using System.Runtime.InteropServices;
using System.Text.Json;
using WinGuiMcp.Common;

namespace WinGuiMcp.Tests;

/// <summary>
/// wgui-mquv0 AC-11: every window in <c>list_windows</c> has <c>rect</c>, <c>monitor</c>, <c>dpi</c> and
/// <c>isCloaked</c>. Uses a small window of its own that never takes the focus; sends no input.
/// </summary>
public sealed class ListWindowsGeometryTests
{
    private static readonly string[] Fields =
        ["handle", "title", "processName", "pid", "isForeground", "isMinimized", "rect", "monitor", "dpi", "isCloaked"];

    [Fact]
    public void Every_window_keeps_the_old_fields_and_adds_the_geometry()
    {
        using var own = new OwnWindow();
        var windows = List(null, includeMinimized: true);

        Assert.Contains(windows, w => w.GetProperty("handle").GetInt32() == (int)own.Handle);
        Assert.All(windows, w =>
        {
            Assert.Equal(Fields, w.EnumerateObject().Select(p => p.Name));
            Assert.Equal(["x", "y", "width", "height"], w.GetProperty("rect").EnumerateObject().Select(p => p.Name));
            Assert.False(string.IsNullOrEmpty(w.GetProperty("monitor").GetString()));
            Assert.True(w.GetProperty("dpi").GetInt32() > 0);
            Assert.True(w.GetProperty("isCloaked").ValueKind is JsonValueKind.True or JsonValueKind.False);
        });
    }

    [Fact]
    public void Values_match_what_Windows_reports_for_the_window()
    {
        using var own = new OwnWindow();
        var w = own.Find(includeMinimized: false);

        Assert.True(GetWindowRect(own.Handle, out var r));
        var rect = w.GetProperty("rect");
        Assert.Equal((r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top),
            (rect.GetProperty("x").GetInt32(), rect.GetProperty("y").GetInt32(),
                rect.GetProperty("width").GetInt32(), rect.GetProperty("height").GetInt32()));
        Assert.Equal((OwnWindow.X, OwnWindow.Y), (r.Left, r.Top));
        Assert.Equal(PrimaryMonitorName(), w.GetProperty("monitor").GetString());
        Assert.Equal((int)GetDpiForWindow(own.Handle), w.GetProperty("dpi").GetInt32());
        Assert.False(w.GetProperty("isCloaked").GetBoolean());
    }

    [Fact]
    public void Cloaked_window_stays_listed_and_is_flagged()
    {
        using var own = new OwnWindow();
        var on = 1;
        Assert.Equal(0, DwmSetWindowAttribute(own.Handle, DwmwaCloak, ref on, sizeof(int)));

        Assert.True(own.Find(includeMinimized: false).GetProperty("isCloaked").GetBoolean());
    }

    [Fact]
    public void Minimized_window_still_names_the_monitor_it_restores_to()
    {
        using var own = new OwnWindow();
        ShowWindow(own.Handle, SwShowMinNoActive);

        var w = own.Find(includeMinimized: true);
        Assert.True(w.GetProperty("isMinimized").GetBoolean());
        Assert.Equal(PrimaryMonitorName(), w.GetProperty("monitor").GetString());
    }

    private static List<JsonElement> List(string? filter, bool includeMinimized)
    {
        using var tools = TestServiceFactoryExtensions.CreateDisposable();
        using var doc = JsonDocument.Parse(ToolResponse.Serialize(tools.Service.ListWindows(filter, includeMinimized)));
        return doc.RootElement.GetProperty("windows").EnumerateArray().Select(w => w.Clone()).ToList();
    }

    private static string PrimaryMonitorName()
    {
        // The primary monitor always contains the origin.
        var info = new MonitorInfoEx { Size = Marshal.SizeOf<MonitorInfoEx>() };
        Assert.True(GetMonitorInfoW(MonitorFromPoint(default, 2), ref info));
        return info.Device;
    }

    /// <summary>A visible top-level window in this process, shown without activation, read in physical pixels.</summary>
    private sealed class OwnWindow : IDisposable
    {
        public const int X = 60, Y = 70;
        private readonly string _title = "WinGuiMcp geometry " + Guid.NewGuid().ToString("N");
        private readonly nint _previousContext = SetThreadDpiAwarenessContext(-4);

        public nint Handle { get; }

        public OwnWindow()
        {
            const uint noActivate = 0x08000000, popupVisible = 0x90000000;
            Handle = CreateWindowExW(noActivate, "STATIC", _title, popupVisible, X, Y, 240, 120, 0, 0, 0, 0);
            Assert.NotEqual(0, Handle);
        }

        public JsonElement Find(bool includeMinimized) => Assert.Single(List(_title, includeMinimized));

        public void Dispose()
        {
            DestroyWindow(Handle);
            SetThreadDpiAwarenessContext(_previousContext);
        }
    }

    private const int DwmwaCloak = 13;
    private const int SwShowMinNoActive = 7;

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfoEx
    {
        public int Size;
        public Rect Monitor;
        public Rect Work;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowExW(uint exStyle, string className, string title, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(nint hwnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hwnd, int cmd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint hwnd, out Rect rect);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);

    [DllImport("user32.dll")]
    private static extern nint SetThreadDpiAwarenessContext(nint context);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromPoint(Point point, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfoEx info);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);
}
