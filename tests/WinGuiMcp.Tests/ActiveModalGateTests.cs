using System.Runtime.InteropServices;
using System.Text.Json;
using WinGuiMcp.Common;

namespace WinGuiMcp.Tests;

/// <summary>wgui-fz3uh on a real desktop: a message box without an owner, which leaves the main window enabled, is reported.</summary>
[Collection("Phase1Gate")]
public class ActiveModalGateTests
{
    [Fact]
    public void AMessageBoxWithoutAnOwner_IsReported()
    {
        var title = "WinGuiMcp modal gate " + Guid.NewGuid().ToString("N");
        var main = CreateWindowExW(0x08000000 /* WS_EX_NOACTIVATE */, "STATIC", "WinGuiMcp modal gate main", 0x90000000, 60, 60, 240, 120, 0, 0, 0, 0);
        Assert.NotEqual(0, main);
        var box = new Thread(() => MessageBoxW(0, "Closed by the test.", title, 0)) { IsBackground = true };
        box.Start();
        nint dialog = 0;
        try
        {
            Assert.True(SpinWait.SpinUntil(() => (dialog = FindWindowW("#32770", title)) != 0 && IsWindowVisible(dialog), TimeSpan.FromSeconds(10)));

            using var tools = TestServiceFactoryExtensions.CreateDisposable();
            using var doc = JsonDocument.Parse(ToolResponse.Serialize(tools.Service.GetActiveModal((int)main)));
            var result = doc.RootElement;
            Assert.True(result.GetProperty("isMainWindowEnabled").GetBoolean());
            Assert.True(result.GetProperty("hasModal").GetBoolean());
            var candidate = Assert.Single(result.GetProperty("candidates").EnumerateArray(), c => c.GetProperty("handle").GetInt32() == (int)dialog);
            Assert.Equal(title, candidate.GetProperty("title").GetString());
            Assert.Equal("#32770", candidate.GetProperty("className").GetString());
            Assert.Equal(JsonValueKind.Null, candidate.GetProperty("owner").ValueKind);
        }
        finally
        {
            if (dialog != 0)
                PostMessageW(dialog, 0x0010 /* WM_CLOSE */, 0, 0);
            box.Join(TimeSpan.FromSeconds(5));
            DestroyWindow(main);
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(nint owner, string text, string caption, uint type);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindowW(string className, string title);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowExW(uint exStyle, string className, string title, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint hwnd);

    [DllImport("user32.dll")]
    private static extern bool PostMessageW(nint hwnd, uint message, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(nint hwnd);
}
