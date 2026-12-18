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
/// wgui-vikzx: keyboard input reaches only the window the caller named, and never a protected one.
/// Headless: every call here must fail before it focuses a window or sends a key. Text is empty and the only real
/// window is a hidden one this test owns, so a regression cannot type into the developer's foreground window.
/// </summary>
public class KeyboardTargetTests
{
    private const nint Target = 0x1000;
    private const nint Thief = 0x2000;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowExW(uint exStyle, string className, string title, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);

    private static Func<nint> Sequence(params nint[] values)
    {
        var i = 0;
        return () => values[Math.Min(i++, values.Length - 1)];
    }

    private static void Protect(nint window, nint protectedWindow) =>
        new ProtectedWindows(new Dictionary<nint, string> { [protectedWindow] = ProtectedWindows.ReasonHostWindow }, [], h => h, _ => "")
            .Check(window, allowSelf: false, "press_key");

    [Fact]
    public void Repeats_AllSentWhileTheTargetKeepsTheForeground()
    {
        var sent = new List<nint>();
        ToolService.SendToVerifiedWindow(3, Target, Sequence(Target), _ => { }, sent.Add);
        Assert.Equal([Target, Target, Target], sent);
    }

    [Fact]
    public void Repeats_StopWhenAnotherWindowTakesTheForeground()
    {
        var sent = new List<nint>();
        var ex = Assert.Throws<ToolException>(() =>
            ToolService.SendToVerifiedWindow(5, Target, Sequence(Target, Target, Thief), _ => { }, sent.Add));
        Assert.Equal(ErrorCodes.FocusFailed, ex.Error.Code);
        Assert.Equal(2, sent.Count);
        Assert.Equal(2, ex.Error.Details!["sentCount"]);
        Assert.Equal((int)Target, ex.Error.Details["handle"]);
        Assert.Equal((int)Thief, ex.Error.Details["foregroundHwnd"]);
    }

    [Fact]
    public void Repeats_WithoutHandle_StopWhenTheForegroundBecomesProtected()
    {
        var sent = new List<nint>();
        var ex = Assert.Throws<ToolException>(() =>
            ToolService.SendToVerifiedWindow(5, null, Sequence(Target, Thief), w => Protect(w, Thief), sent.Add));
        Assert.Equal(ErrorCodes.TargetNotAllowed, ex.Error.Code);
        Assert.Equal([Target], sent);
        Assert.Equal(1, ex.Error.Details!["sentCount"]);
    }

    [Fact]
    public void Repeats_ProtectedFromTheStart_SendNothing()
    {
        var sent = new List<nint>();
        var ex = Assert.Throws<ToolException>(() =>
            ToolService.SendToVerifiedWindow(2, null, Sequence(Thief), w => Protect(w, Thief), sent.Add));
        Assert.Empty(sent);
        Assert.Equal(0, ex.Error.Details!["sentCount"]);
    }

    [Theory]
    [InlineData("type_text", 0, ErrorCodes.InvalidArgument)]
    [InlineData("type_text", int.MaxValue, ErrorCodes.WindowGone)]
    [InlineData("hotkey", 0, ErrorCodes.InvalidArgument)]
    [InlineData("hotkey", int.MaxValue, ErrorCodes.WindowGone)]
    [InlineData("press_key", 0, ErrorCodes.InvalidArgument)]
    [InlineData("press_key", int.MaxValue, ErrorCodes.WindowGone)]
    public async Task InvalidHandle_FailsInsteadOfUsingTheForegroundWindow(string tool, int handle, string code)
    {
        Assert.Equal(code, await ErrorCodeOf(TestServiceFactory.Create(), tool, handle));
    }

    [Theory]
    [InlineData("type_text")]
    [InlineData("hotkey")]
    [InlineData("press_key")]
    public async Task NonIntegerHandle_IsRefusedInsteadOfIgnored(string tool)
    {
        // Dropping it would send the keys to the foreground window. The message check matters: "ctrl" alone is InvalidArgument too.
        var result = await Execute(TestServiceFactory.Create(), tool, "132456");
        Assert.True(result.IsError);
        var error = Assert.IsType<JsonElement>(result.StructuredContent);
        Assert.Equal(ErrorCodes.InvalidArgument, error.GetProperty("code").GetString());
        Assert.Contains("handle must be an integer", error.GetProperty("message").GetString());
    }

    [Theory]
    [InlineData("type_text")]
    [InlineData("hotkey")]
    [InlineData("press_key")]
    public void ProtectedHandle_IsRefusedBeforeItIsFocused(string tool)
    {
        var hidden = CreateWindowExW(0, "STATIC", "WinGuiMcp keyboard target test", 0, 0, 0, 10, 10, 0, 0, 0, 0);
        Assert.NotEqual(0, hidden);
        try
        {
            var windows = new WindowEnumerator();
            var tools = new ToolService(new SnapshotSession(new SystemClock()), windows, new UiaSnapshotBuilder(),
                new PatternExecutor(new InputSimulator(), windows), new InputSimulator(), new WindowCapture(),
                protectedWindows: new ProtectedWindows(
                    new Dictionary<nint, string> { [hidden] = ProtectedWindows.ReasonHostWindow }, [], h => h, _ => ""));

            // Synchronous on purpose: Windows destroys the window when the thread that created it exits.
            var ex = Assert.Throws<ToolException>(() => tool switch
            {
                "type_text" => tools.TypeText("", null, false, false, false, handle: (int)hidden),
                "hotkey" => tools.Hotkey("ctrl", (int)hidden, false),
                _ => tools.PressKey("ctrl", (int)hidden)
            });
            Assert.Equal(ErrorCodes.TargetNotAllowed, ex.Error.Code);
            Assert.False(IsWindowVisible(hidden)); // FocusWindow would have shown it
        }
        finally
        {
            DestroyWindow(hidden);
        }
    }

    private static async Task<string?> ErrorCodeOf(ToolService tools, string tool, int handle)
    {
        var result = await Execute(tools, tool, handle);
        Assert.True(result.IsError);
        return Assert.IsType<JsonElement>(result.StructuredContent).GetProperty("code").GetString();
    }

    /// <summary>Goes through execute_tool dispatch. The key "ctrl" alone is not a valid chord, so it can never be sent.</summary>
    private static Task<ModelContextProtocol.Protocol.CallToolResult> Execute(ToolService tools, string tool, JsonNode handle)
    {
        var args = new JsonObject { ["handle"] = handle };
        args[tool switch { "type_text" => "text", "hotkey" => "keys", _ => "key" }] = tool == "type_text" ? "" : "ctrl";
        return new Phase1Tools(tools).ExecuteTool(tool, args);
    }
}
