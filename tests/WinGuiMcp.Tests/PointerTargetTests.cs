using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using WinGuiMcp.Action;
using WinGuiMcp.Capture;
using WinGuiMcp.Common;
using WinGuiMcp.Perception;
using WinGuiMcp.Platform;
using WinGuiMcp.Session;
using WinGuiMcp.Tools;

namespace WinGuiMcp.Tests;

/// <summary>
/// wgui-xs15j AC-5: coordinate click, scroll and drag with <c>handle</c> act only while that window holds the foreground.
/// Headless: the ordering is tested with fakes, and the calls on real tools pass no point, so even a regression cannot
/// click or scroll on the developer's desktop.
/// </summary>
public class PointerTargetTests
{
    private const nint Target = 0x1000;
    private const nint Thief = 0x2000;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowExW(uint exStyle, string className, string title, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);

    [Fact]
    public void Handle_IsFocusedThenThePointsAreGuardedThenInputIsSent()
    {
        var log = new List<string>();
        ToolService.SendToFocusedWindow(Target, h => log.Add($"focus {h}"), () => Target, () => log.Add("guard"), () => log.Add("send"));
        Assert.Equal([$"focus {Target}", "guard", "send"], log);
    }

    [Fact]
    public void AnotherWindowInFrontAfterFocusing_FailsAndSendsNothing()
    {
        var sent = false;
        var ex = Assert.Throws<ToolException>(() =>
            ToolService.SendToFocusedWindow(Target, _ => { }, () => Thief, () => { }, () => sent = true));
        Assert.Equal(ErrorCodes.FocusFailed, ex.Error.Code);
        Assert.Equal((int)Thief, ex.Error.Details!["foregroundHwnd"]);
        Assert.False(sent);
    }

    [Fact]
    public void ForegroundLostWhileThePointsAreGuarded_FailsAndSendsNothing()
    {
        var foreground = Target;
        var sent = false;
        var ex = Assert.Throws<ToolException>(() =>
            ToolService.SendToFocusedWindow(Target, _ => { }, () => foreground, () => foreground = Thief, () => sent = true));
        Assert.Equal(ErrorCodes.FocusFailed, ex.Error.Code);
        Assert.False(sent);
    }

    [Fact]
    public void FailedFocus_SendsNothing()
    {
        var sent = false;
        Assert.Throws<ToolException>(() => ToolService.SendToFocusedWindow(Target,
            _ => throw new ToolException(ErrorCodes.FocusFailed, "no"), () => Target, () => { }, () => sent = true));
        Assert.False(sent);
    }

    [Fact]
    public void WithoutHandle_NothingIsFocusedOrVerified()
    {
        var log = new List<string>();
        ToolService.SendToFocusedWindow(null, _ => log.Add("focus"), () => Thief, () => log.Add("guard"), () => log.Add("send"));
        Assert.Equal(["guard", "send"], log);
    }

    [Fact]
    public void RefFromAnotherWindow_IsInvalid()
    {
        Assert.Equal(ErrorCodes.InvalidArgument,
            Assert.Throws<ToolException>(() => ToolService.EnsureRefInWindow("w1e2", Thief, (int)Target)).Error.Code);
        ToolService.EnsureRefInWindow("w1e2", Target, (int)Target);
        ToolService.EnsureRefInWindow("w1e2", Target, null);
    }

    [Theory]
    [InlineData("click", 0, ErrorCodes.InvalidArgument, "non-zero")]
    [InlineData("scroll", 0, ErrorCodes.InvalidArgument, "non-zero")]
    [InlineData("drag", 0, ErrorCodes.InvalidArgument, "non-zero")]
    [InlineData("click", int.MaxValue, ErrorCodes.WindowGone, "no longer valid")]
    [InlineData("scroll", int.MaxValue, ErrorCodes.WindowGone, "no longer valid")]
    [InlineData("drag", int.MaxValue, ErrorCodes.WindowGone, "no longer valid")]
    // Dropping an unreadable handle would click without checking the foreground.
    [InlineData("click", "132456", ErrorCodes.InvalidArgument, "handle must be an integer")]
    [InlineData("scroll", "132456", ErrorCodes.InvalidArgument, "handle must be an integer")]
    [InlineData("drag", "132456", ErrorCodes.InvalidArgument, "handle must be an integer")]
    public async Task BadHandle_IsRefusedThroughExecuteTool(string tool, object handle, string code, string message)
    {
        var result = await new Phase1Tools(TestServiceFactory.Create())
            .ExecuteTool(tool, new JsonObject { ["handle"] = JsonValue.Create(handle) });
        Assert.True(result.IsError);
        var error = Assert.IsType<JsonElement>(result.StructuredContent);
        Assert.Equal(code, error.GetProperty("code").GetString());
        Assert.Contains(message, error.GetProperty("message").GetString());
    }

    [Theory]
    [InlineData("click")]
    [InlineData("scroll")]
    [InlineData("drag")]
    public async Task BadHandle_IsRefusedByTheMcpTool(string tool)
    {
        var tools = new Phase1Tools(TestServiceFactory.Create());
        var result = await (tool switch
        {
            "click" => tools.Click(handle: int.MaxValue),
            "scroll" => tools.Scroll(handle: int.MaxValue),
            _ => tools.Drag(handle: int.MaxValue)
        });
        Assert.True(result.IsError);
        Assert.Equal(ErrorCodes.WindowGone, Assert.IsType<JsonElement>(result.StructuredContent).GetProperty("code").GetString());
    }

    [Theory]
    [InlineData("click", true, ErrorCodes.TargetNotAllowed)]
    [InlineData("scroll", true, ErrorCodes.TargetNotAllowed)]
    [InlineData("drag", true, ErrorCodes.TargetNotAllowed)]
    // A call without a point is refused before it moves the focus.
    [InlineData("click", false, ErrorCodes.InvalidArgument)]
    [InlineData("scroll", false, ErrorCodes.InvalidArgument)]
    [InlineData("drag", false, ErrorCodes.InvalidArgument)]
    public void RefusedCall_DoesNotFocusTheWindow(string tool, bool isProtected, string code)
    {
        var hidden = CreateWindowExW(0, "STATIC", "WinGuiMcp pointer target test", 0, 0, 0, 10, 10, 0, 0, 0, 0);
        Assert.NotEqual(0, hidden);
        try
        {
            var windows = new WindowEnumerator();
            var hosts = new Dictionary<nint, string>();
            if (isProtected)
                hosts[hidden] = ProtectedWindows.ReasonHostWindow;
            var tools = new ToolService(new SnapshotSession(new SystemClock()), windows, new UiaSnapshotBuilder(),
                new PatternExecutor(new InputSimulator(), windows), new InputSimulator(), new WindowCapture(),
                protectedWindows: new ProtectedWindows(hosts, [], h => h, _ => ""));

            var ex = Assert.Throws<ToolException>(() => tool switch
            {
                "click" => tools.Click(null, null, null, "left", 1, false, handle: (int)hidden),
                "scroll" => tools.Scroll(null, null, null, "down", 1, false, handle: (int)hidden),
                _ => tools.Drag(null, null, null, null, null, null, "left", false, handle: (int)hidden)
            });
            Assert.Equal(code, ex.Error.Code);
            Assert.False(IsWindowVisible(hidden)); // FocusWindow would have shown it
        }
        finally
        {
            DestroyWindow(hidden);
        }
    }
}
