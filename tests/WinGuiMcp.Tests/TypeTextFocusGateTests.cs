using System.Text.Json;
using WinGuiMcp.Common;
using WinGuiMcp.Platform;
using Xunit;
using Xunit.Abstractions;

namespace WinGuiMcp.Tests;

// wgui-q1qxw: type_text sends keys only to a confirmed focus, replaces by default, and reports submitted.
// Targets the WPF sample this test launches; keys are sent only after the sample is confirmed in the foreground.
[Collection("Phase1Gate")]
public class TypeTextFocusGateTests(ITestOutputHelper output)
{
    private static JsonElement Json(object result) => JsonDocument.Parse(ToolResponse.Serialize(result)).RootElement.Clone();

    private static string Text(WinGuiMcp.Tools.ToolService tools, string r) => Json(tools.GetText(r)).GetProperty("text").GetString() ?? "";

    private static (WinGuiMcp.Tools.ToolService Tools, int Handle, string Editable, string Unfocusable) Open(DisposableToolService t, LaunchedAppScope scope)
    {
        var exe = SamplePathHelper.RequireSampleExe("WinGuiMcp.WpfSample", "WinGuiMcp.WpfSample.exe");
        var launch = t.Service.LaunchApp(exe, null, null, 15000);
        scope.Track(launch);
        var handle = GateTestHelpers.ReadHandle(launch);
        t.Service.FocusWindow(handle);
        t.Service.Snapshot(handle, "window", "control", includeOffscreen: false);
        var editable = GateTestHelpers.ReadRef(t.Service.FindElement(handle, "automationId", "editableInput", nth: 0, match: "exact"));
        var unfocusable = GateTestHelpers.ReadRef(t.Service.FindElement(handle, "automationId", "unfocusableInput", nth: 0, match: "exact"));
        return (t.Service, handle, editable, unfocusable);
    }

    // SendInput only queues keys; the app processes them after type_text returns.
    private static string WaitForText(WinGuiMcp.Tools.ToolService tools, string r, string expected)
    {
        var deadline = DateTime.UtcNow.AddSeconds(3);
        string now;
        while ((now = Text(tools, r)) != expected && DateTime.UtcNow < deadline)
            Thread.Sleep(50);
        return now;
    }

    private static void RequireForeground(int handle) =>
        Assert.True(NativeMethods.GetForegroundWindow() == handle, "sample window is not in the foreground; nothing was sent");

    [Fact]
    public void ValuePattern_replaces_by_default_and_appends_only_when_asked()
    {
        using var t = TestServiceFactoryExtensions.CreateDisposable();
        using var scope = new LaunchedAppScope();
        var (tools, handle, editable, _) = Open(t, scope);

        tools.SetValue(editable, "AI mask", includeSnapshot: false);
        var replaced = Json(tools.TypeText("Subject", editable, clearFirst: false, submit: false, includeSnapshot: false));
        Assert.Equal("ValuePattern", replaced.GetProperty("method").GetString());
        Assert.Equal("Subject", Text(tools, editable));

        tools.TypeText(" two", editable, clearFirst: false, submit: false, includeSnapshot: false, append: true);
        Assert.Equal("Subject two", Text(tools, editable));

        RequireForeground(handle);
        var submitted = Json(tools.TypeText("done", editable, clearFirst: false, submit: true, includeSnapshot: false));
        output.WriteLine("focusable submit: " + submitted);
        Assert.True(submitted.GetProperty("submitted").GetBoolean());
    }

    [Fact]
    public void Keyboard_into_an_unfocusable_element_fails_and_sends_nothing()
    {
        using var t = TestServiceFactoryExtensions.CreateDisposable();
        using var scope = new LaunchedAppScope();
        var (tools, handle, editable, unfocusable) = Open(t, scope);

        tools.TypeText("keep", unfocusable, clearFirst: false, submit: false, includeSnapshot: false, method: "pattern");
        // Focus the editable box: keys sent to an unverified focus would land here.
        tools.TypeText("safe", editable, clearFirst: true, submit: false, includeSnapshot: false, method: "keyboard");
        Assert.Equal("safe", WaitForText(tools, editable, "safe"));

        RequireForeground(handle);
        var ex = Assert.Throws<ToolException>(() =>
            tools.TypeText("X", unfocusable, clearFirst: true, submit: true, includeSnapshot: false, method: "keyboard"));
        Assert.Equal(ErrorCodes.FocusFailed, ex.Error.Code);
        Thread.Sleep(500); // any keys that were sent would have arrived by now
        Assert.Equal("safe", Text(tools, editable));
        Assert.Equal("keep", Text(tools, unfocusable));
    }

    [Fact]
    public void Refused_keyboard_call_does_not_bring_its_window_forward()
    {
        // wgui-1h44i: the focusability check runs before FocusWindow, so a refused call leaves the foreground alone
        // (FocusWindow would switch windows and may send an Alt tap to the current foreground app).
        using var t = TestServiceFactoryExtensions.CreateDisposable();
        using var scope = new LaunchedAppScope();
        var (tools, first, _, unfocusable) = Open(t, scope);

        var exe = SamplePathHelper.RequireSampleExe("WinGuiMcp.WpfSample", "WinGuiMcp.WpfSample.exe");
        var secondLaunch = tools.LaunchApp(exe, null, null, 15000);
        scope.Track(secondLaunch);
        var secondHandle = GateTestHelpers.ReadHandle(secondLaunch);
        Assert.NotEqual(first, secondHandle);
        tools.FocusWindow(secondHandle);
        RequireForeground(secondHandle);

        var ex = Assert.Throws<ToolException>(() =>
            tools.TypeText("X", unfocusable, clearFirst: true, submit: true, includeSnapshot: false, method: "keyboard"));
        Assert.Equal(ErrorCodes.FocusFailed, ex.Error.Code);
        Assert.Equal(secondHandle, (int)NativeMethods.GetForegroundWindow());
    }

    [Fact]
    public void Submit_is_skipped_when_focus_is_not_on_the_target()
    {
        using var t = TestServiceFactoryExtensions.CreateDisposable();
        using var scope = new LaunchedAppScope();
        var (tools, handle, editable, unfocusable) = Open(t, scope);

        tools.TypeText("safe", editable, clearFirst: true, submit: false, includeSnapshot: false, method: "keyboard");
        Assert.Equal("safe", WaitForText(tools, editable, "safe"));
        RequireForeground(handle);
        var r = Json(tools.TypeText("value", unfocusable, clearFirst: false, submit: true, includeSnapshot: false));
        output.WriteLine("unfocusable submit: " + r);
        Assert.Equal("ValuePattern", r.GetProperty("method").GetString());
        Assert.False(r.GetProperty("submitted").GetBoolean());
        Assert.Equal("value", Text(tools, unfocusable));
        Thread.Sleep(500);
        Assert.Equal("safe", Text(tools, editable));
    }
}
