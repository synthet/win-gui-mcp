using System.Text.Json;
using WinGuiMcp.Common;
using WinGuiMcp.Perception;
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
        var firstHandle = first.GetProperty("handle").GetInt32();
        if (first.GetProperty("isNew").GetBoolean())
            launchedApp.TrackHandle(firstHandle);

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

    // The fallback after the wait, on a real Calculator: its frame window is recognised by the app it hosts.
    [Fact]
    public void OpenCalculator_IsFoundByTheFallbackWithIsNewFalse()
    {
        using var tools = TestServiceFactoryExtensions.CreateDisposable();
        using var launchedApp = new LaunchedAppScope();
        var launch = Json(tools.Service.LaunchApp("calc.exe", null, null, 15000));
        var handle = launch.GetProperty("handle").GetInt32();
        if (launch.GetProperty("isNew").GetBoolean())
            launchedApp.TrackHandle(handle);

        // Calculator's own window starts as a top-level window and then moves into the frame, so look at its root.
        // launch_app waits only a limited time for the app to be inside the frame.
        var root = 0;
        WindowInfo? window = null;
        string? hosted = null;
        Assert.True(GateTestHelpers.WaitUntil(() =>
        {
            root = (int)NativeMethods.GetAncestor(handle, NativeMethods.GA_ROOT);
            window = new WindowEnumerator().ListWindows(null, includeMinimized: true).SingleOrDefault(w => w.Handle == root);
            hosted = window is null ? null : WindowEnumerator.DescribeWindow(window).HostedProcess;
            return hosted is not null;
        }), $"The window held no app after 10 s: launched={launch}, root={root}, process={window?.ProcessName}");
        output.WriteLine($"launched={launch}, root={root}, process={window!.ProcessName}, hosted={hosted}");
        var found = WindowEnumerator.ChooseLaunchWindow([window], new HashSet<int> { root }, _ => false,
            WindowEnumerator.DescribeWindow, allowExisting: true, "calc.exe", null, -1, "calc");
        Assert.Equal(root, found?.Handle);
        Assert.False(found!.IsNew);
    }

    // wgui-t1saf: wt.exe hands off to WindowsTerminal and exits. Launches only; no input. Skipped when Windows
    // Terminal is missing or already running, so the cleanup can never close a terminal the user has open.
    [WindowsTerminalFact]
    public void WtLaunch_ReturnsTheNewWindowsTerminalWindow()
    {
        Assert.Null(WindowsTerminalFactAttribute.WhyNot());   // the skip was decided when the tests were discovered

        using var tools = TestServiceFactoryExtensions.CreateDisposable();
        using var launchedApp = new LaunchedAppScope();
        var launch = tools.Service.LaunchApp("wt.exe", null, null, 15000);
        launchedApp.Track(launch);
        var result = Json(launch);
        output.WriteLine($"branch: {result}");
        Assert.True(result.GetProperty("isNew").GetBoolean());
        using var owner = System.Diagnostics.Process.GetProcessById(result.GetProperty("pid").GetInt32());
        Assert.Equal("WindowsTerminal", owner.ProcessName);
    }

    private sealed class WindowsTerminalFactAttribute : FactAttribute
    {
        public WindowsTerminalFactAttribute() => Skip = WhyNot();

        public static string? WhyNot() =>
            System.Diagnostics.Process.GetProcessesByName("WindowsTerminal").Length > 0 ? "Windows Terminal is already open."
            : (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Any(d => File.Exists(Path.Combine(d, "wt.exe"))) ? null : "wt.exe is not installed.";
    }

    private static JsonElement Json(object result) =>
        JsonDocument.Parse(ToolResponse.Serialize(result)).RootElement.Clone();
}
