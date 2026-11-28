using System.Text.Json;
using WinGuiMcp.Common;

namespace WinGuiMcp.Tests;

/// <summary>wgui-0vgx7 on a real desktop: focus_window names the foreground window it verified.</summary>
[Collection("Phase1Gate")]
public class FocusWindowGateTests
{
    [Fact]
    public void FocusWindow_ReportsTheVerifiedForegroundWindow()
    {
        using var tools = TestServiceFactoryExtensions.CreateDisposable();
        using var launchedApp = new LaunchedAppScope();

        var launch = tools.Service.LaunchApp("notepad.exe", null, null, 15000);
        launchedApp.Track(launch);
        var handle = GateTestHelpers.ReadHandle(launch);

        var result = tools.Service.FocusWindow(handle);

        using var doc = JsonDocument.Parse(ToolResponse.Serialize(result));
        Assert.True(doc.RootElement.GetProperty("focused").GetBoolean());
        Assert.Equal(handle, doc.RootElement.GetProperty("foregroundHwnd").GetInt32());
        Assert.False(string.IsNullOrEmpty(doc.RootElement.GetProperty("foregroundTitle").GetString()));
    }
}
