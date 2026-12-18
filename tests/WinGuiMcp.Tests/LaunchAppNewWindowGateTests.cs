using System.Text.Json;
using WinGuiMcp.Common;
using WinGuiMcp.Platform;
using Xunit;
using Xunit.Abstractions;

namespace WinGuiMcp.Tests;

// wgui-tjexv AC-4: with a Notepad window already open, a second launch_app returns a window that was not there
// before the launch (isNew: true), or an existing Notepad window with isNew: false, or Timeout. Launches only; no input.
[Collection("Phase1Gate")]
public class LaunchAppNewWindowGateTests(ITestOutputHelper output)
{
    [Fact]
    public void SecondNotepadLaunch_ReturnsAWindowNotInThePreLaunchSet()
    {
        using var tools = TestServiceFactoryExtensions.CreateDisposable();
        using var launchedApp = new LaunchedAppScope();

        var first = Json(tools.Service.LaunchApp("notepad.exe", null, null, 15000));
        launchedApp.TrackHandle(first.GetProperty("handle").GetInt32());
        var firstHandle = first.GetProperty("handle").GetInt32();

        var before = WindowEnumerator.TopLevelHandles();
        Assert.Contains(firstHandle, before);

        JsonElement second;
        try
        {
            second = Json(tools.Service.LaunchApp("notepad.exe", null, null, 15000));
        }
        catch (ToolException ex) when (ex.Error.Code == ErrorCodes.Timeout)
        {
            output.WriteLine("branch: Timeout");
            return;
        }

        var handle = second.GetProperty("handle").GetInt32();
        var isNew = second.GetProperty("isNew").GetBoolean();
        output.WriteLine($"branch: isNew={isNew}, first={firstHandle}, second={handle}");
        if (isNew)
        {
            launchedApp.TrackHandle(handle);
            Assert.DoesNotContain(handle, before);
            Assert.NotEqual(firstHandle, handle);
        }
        else
        {
            Assert.Contains(handle, before);
        }
    }

    // wgui-t1saf: wt.exe hands off to WindowsTerminal and exits. Launches only; no input. Returns early when Windows
    // Terminal is missing or already running, so the cleanup can never close a terminal the user has open.
    [Fact]
    public void WtLaunch_ReturnsTheNewWindowsTerminalWindow()
    {
        if (System.Diagnostics.Process.GetProcessesByName("WindowsTerminal").Length > 0)
        {
            output.WriteLine("branch: not run, Windows Terminal is already open");
            return;
        }

        using var tools = TestServiceFactoryExtensions.CreateDisposable();
        using var launchedApp = new LaunchedAppScope();
        object launch;
        try
        {
            launch = tools.Service.LaunchApp("wt.exe", null, null, 15000);
        }
        catch (ToolException ex) when (ex.Error.Code == ErrorCodes.LaunchFailed)
        {
            output.WriteLine("branch: not run, wt.exe is not installed");
            return;
        }

        launchedApp.Track(launch);
        var result = Json(launch);
        output.WriteLine($"branch: {result}");
        Assert.True(result.GetProperty("isNew").GetBoolean());
        using var owner = System.Diagnostics.Process.GetProcessById(result.GetProperty("pid").GetInt32());
        Assert.Equal("WindowsTerminal", owner.ProcessName);
    }

    private static JsonElement Json(object result) =>
        JsonDocument.Parse(ToolResponse.Serialize(result)).RootElement.Clone();
}
