using System.Runtime.InteropServices;
using System.Text.Json;
using WinGuiMcp.Action;
using WinGuiMcp.Common;
using WinGuiMcp.Platform;
using WinGuiMcp.Tools;
using Xunit;

namespace WinGuiMcp.Tests;

/// <summary>
/// wgui-vikzx on a real desktop. Two copies of the WPF sample: keys meant for the one behind must reach it and not the
/// one in front. Keys are sent only after one of the samples is confirmed in the foreground.
/// </summary>
[Collection("Phase1Gate")]
public class KeyboardTargetGateTests
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindowExW(nint parent, nint after, string? className, string? title);

    private static JsonElement Json(object result) => JsonDocument.Parse(ToolResponse.Serialize(result)).RootElement.Clone();

    private static string Text(ToolService tools, string r) => Json(tools.GetText(r)).GetProperty("text").GetString() ?? "";

    // SendInput only queues keys; the app processes them after the call returns.
    private static string WaitForText(ToolService tools, string r, string expected)
    {
        var deadline = DateTime.UtcNow.AddSeconds(3);
        string now;
        while ((now = Text(tools, r)) != expected && DateTime.UtcNow < deadline)
            Thread.Sleep(50);
        return now;
    }

    private static (int Handle, string Editable) Open(ToolService tools, LaunchedAppScope scope, string text)
    {
        var launch = tools.LaunchApp(SamplePathHelper.RequireSampleExe("WinGuiMcp.WpfSample", "WinGuiMcp.WpfSample.exe"), null, null, 15000);
        scope.Track(launch);
        var handle = GateTestHelpers.ReadHandle(launch);
        tools.FocusWindow(handle);
        tools.Snapshot(handle, "window", "control", includeOffscreen: false);
        var editable = GateTestHelpers.ReadRef(tools.FindElement(handle, "automationId", "editableInput", nth: 0, match: "exact"));
        tools.TypeText(text, editable, clearFirst: true, submit: false, includeSnapshot: false, method: "keyboard");
        Assert.Equal(text, WaitForText(tools, editable, text));
        return (handle, editable);
    }

    private static void AssertTarget(object result, int handle)
    {
        var json = Json(result);
        Assert.Equal("SendInput", json.GetProperty("method").GetString());
        Assert.Equal(handle, json.GetProperty("target").GetProperty("handle").GetInt32());
        Assert.False(string.IsNullOrEmpty(json.GetProperty("target").GetProperty("title").GetString()));
    }

    [Fact]
    public void Keys_reach_the_window_named_by_handle_and_target_reports_it()
    {
        using var t = TestServiceFactoryExtensions.CreateDisposable();
        using var scope = new LaunchedAppScope();
        var tools = t.Service;
        var (behind, behindText) = Open(tools, scope, "behind");
        var (front, frontText) = Open(tools, scope, "front");
        Assert.NotEqual(behind, front);

        Assert.Equal(front, (int)NativeMethods.GetForegroundWindow());
        AssertTarget(tools.TypeText("-123", null, clearFirst: false, submit: false, includeSnapshot: false, handle: behind), behind);
        Assert.Equal("behind-123", WaitForText(tools, behindText, "behind-123"));

        tools.FocusWindow(front);
        AssertTarget(tools.PressKey("Backspace", behind, count: 3), behind);
        Assert.Equal("behind-", WaitForText(tools, behindText, "behind-"));

        tools.FocusWindow(front);
        AssertTarget(tools.Hotkey("Backspace", behind, includeSnapshot: false), behind);
        Assert.Equal("behind", WaitForText(tools, behindText, "behind"));
        Assert.Equal("front", Text(tools, frontText));
    }

    [Fact]
    public void A_handle_that_cannot_take_the_foreground_fails_and_sends_nothing()
    {
        using var t = TestServiceFactoryExtensions.CreateDisposable();
        using var scope = new LaunchedAppScope();
        var tools = t.Service;
        var forms = tools.LaunchApp(SamplePathHelper.RequireSampleExe("WinGuiMcp.WinFormsSample", "WinGuiMcp.WinFormsSample.exe"), null, null, 15000);
        scope.Track(forms);
        // A child window is a valid HWND but is never the foreground window itself.
        var child = FindWindowExW(GateTestHelpers.ReadHandle(forms), 0, null, null);
        Assert.NotEqual(0, child);
        var (_, text) = Open(tools, scope, "safe");

        Assert.Equal(ErrorCodes.FocusFailed, Assert.Throws<ToolException>(() =>
            tools.TypeText("X", null, clearFirst: true, submit: true, includeSnapshot: false, handle: (int)child)).Error.Code);
        Assert.Equal(ErrorCodes.FocusFailed, Assert.Throws<ToolException>(() =>
            tools.PressKey("Backspace", (int)child, count: 2)).Error.Code);
        Thread.Sleep(500); // any keys that were sent would have arrived by now
        Assert.Equal("safe", Text(tools, text));
    }

    [Fact]
    public void Typing_stops_when_the_named_window_is_not_in_front()
    {
        using var t = TestServiceFactoryExtensions.CreateDisposable();
        using var scope = new LaunchedAppScope();
        var (behind, _) = Open(t.Service, scope, "behind");
        var (front, frontText) = Open(t.Service, scope, "front");
        Assert.Equal(front, (int)NativeMethods.GetForegroundWindow());

        var ex = Assert.Throws<ToolException>(() => new InputSimulator().TypeUnicode("X", behind));
        Assert.Equal(ErrorCodes.FocusFailed, ex.Error.Code);
        Assert.Equal(0, ex.Error.Details!["sentCount"]);
        Thread.Sleep(500);
        Assert.Equal("front", Text(t.Service, frontText));
    }
}
