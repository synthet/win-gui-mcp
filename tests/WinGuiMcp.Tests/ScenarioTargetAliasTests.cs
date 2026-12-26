using System.Text.Json.Nodes;
using WinGuiMcp.Action;
using WinGuiMcp.Capture;
using WinGuiMcp.Common;
using WinGuiMcp.Perception;
using WinGuiMcp.Platform;
using WinGuiMcp.Scenarios;
using WinGuiMcp.Session;
using WinGuiMcp.Tools;

namespace WinGuiMcp.Tests;

/// <summary>
/// wgui-mbaws: the target guard checks the window a step names, whichever alias it uses for the argument or the tool.
/// Headless: the windows are made up and SendInput is replaced. A step that gets past the guard ends at a window, ref or
/// file that does not exist, so nothing is touched even when the guard is wrong.
/// </summary>
public sealed class ScenarioTargetAliasTests
{
    private const int Allowed = 0x7FFFFF01, Other = 0x7FFFFF02, Restricted = 0x7FFFFF03;

    // The restricted app is listed on purpose: it must be refused all the same.
    private static readonly ScenarioTarget Target = new(["allowed.exe", "regedit.exe"], null);

    private readonly SnapshotSession _session = new(new SystemClock());
    private int _sent;

    /// <summary>Every step runs with an allowed window in front, so a window that is not checked is not refused by accident.</summary>
    private async Task<StepResult> Run(string tool, JsonObject args, int foreground = Allowed)
    {
        var windows = new WindowEnumerator();
        var input = new InputSimulator(events => { _sent++; return (uint)events.Length; });
        var capture = new WindowCapture();
        using var dispatcher = new UiaDispatcher();
        var tools = new ToolService(_session, windows, new UiaSnapshotBuilder(), new PatternExecutor(input, windows), input, capture, dispatcher);
        var provider = new WinGuiToolStepProvider(tools, _session, capture)
        {
            OwnerOf = Owner,
            OwnerAtPoint = (_, _) => Owner(Allowed),
            ForegroundOwner = () => Owner(foreground)
        };
        return await provider.ExecuteAsync(new StepInvocation(tool, args, DryRun: false, Target, RunDir: ""), CancellationToken.None);
    }

    private static WindowOwner Owner(nint window) =>
        new((int)window, 1, (int)window switch { Allowed => "allowed.exe", Other => "other.exe", _ => "regedit.exe" }, "Test", "Test");

    private string RefIn(int window) => RefFormat.Format(_session.RegisterWindow(window), 1);

    private void AssertRefused(StepResult result, string process)
    {
        Assert.True(result.ErrorCode == ScenarioErrorCodes.TargetNotAllowed, $"{result.ErrorCode}: {result.ErrorMessage}");
        Assert.True(result.GuardViolation);
        Assert.Contains(process, result.ErrorMessage);
        Assert.Equal(0, _sent);
    }

    private static JsonObject Args(string json) => JsonNode.Parse(json)!.AsObject();

    public static TheoryData<string, string, string> StepsWithAHandle()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var alias in new[] { "handle", "hwnd", "windowHandle", "window_handle", "HWND", "WindowHandle", "Window_Handle" })
            data.Add("hotkey", """{"keys":"a"}""", alias);

        foreach (var (tool, args) in new[]
        {
            ("focus_window", "{}"), ("close_window", "{}"), ("set_window_state", """{"state":"normal"}"""),
            ("type_text", """{"text":"a"}"""), ("press_key", """{"key":"a"}"""),
            ("click", """{"x":1,"y":1}"""), ("scroll", """{"x":1,"y":1}"""), ("drag", """{"startX":1,"startY":1,"endX":2,"endY":2}"""),
            // the same tools under other names
            ("activate_window", "{}"), ("WindowPattern.Close", "{}"), ("move_window", """{"state":"normal"}"""),
            ("send_keys", """{"text":"a"}"""), ("shortcut", """{"keys":"a"}"""), ("wingui.hotkey", """{"keys":"a"}"""), ("HotKey", """{"keys":"a"}""")
        })
            data.Add(tool, args, "window_handle");
        return data;
    }

    [Theory]
    [MemberData(nameof(StepsWithAHandle))]
    public async Task AWindowNamedByAnyHandleAlias_IsChecked(string tool, string args, string alias)
    {
        foreach (var (window, process) in new[] { (Other, "other.exe"), (Restricted, "regedit.exe") })
        {
            var step = Args(args);
            step[alias] = window;
            AssertRefused(await Run(tool, step), process);
        }
    }

    [Theory]
    [InlineData("click", "ref")]
    [InlineData("click", "elementRef")]
    [InlineData("click", "element_ref")]
    [InlineData("click", "element")]
    [InlineData("click", "targetRef")]
    [InlineData("click", "ElementRef")]
    [InlineData("InvokePattern.Invoke", "elementRef")]
    [InlineData("toggle", "elementRef")]
    [InlineData("TogglePattern.Toggle", "element")]
    [InlineData("scroll", "element_ref")]
    [InlineData("drag", "sourceRef")]
    [InlineData("drag", "targetRef")]
    public async Task AWindowNamedByAnyRefAlias_IsChecked(string tool, string alias)
    {
        foreach (var (window, process) in new[] { (Other, "other.exe"), (Restricted, "regedit.exe") })
            AssertRefused(await Run(tool, new JsonObject { [alias] = RefIn(window) }), process);
    }

    /// <summary>Also after the server has forgotten the window: the step stops the run and is not retried.</summary>
    [Theory]
    [InlineData("click", "ref")]
    [InlineData("drag", "sourceRef")]
    public async Task ARefOfAClosedWindow_IsRefused(string tool, string alias)
    {
        var step = new JsonObject { [alias] = RefIn(Allowed) };
        _session.RemoveWindow(Allowed);
        AssertRefused(await Run(tool, step), "no longer open");
    }

    [Theory]
    [InlineData("launch_app")]
    [InlineData("open_app")]
    [InlineData("start_app")]
    [InlineData("wingui.launch_app")]
    [InlineData("Launch_App")]
    [InlineData("Open_App")]
    public async Task ALaunchUnderAnyToolName_IsChecked(string tool)
    {
        // Neither file exists, so an unchecked launch fails instead of starting something.
        foreach (var process in new[] { "other.exe", "regedit.exe" })
            AssertRefused(await Run(tool, new JsonObject { ["path"] = $@"C:\wingui-does-not-exist\{process}", ["waitForWindowMs"] = 0 }), process);
    }

    [Theory]
    [InlineData("handle")]
    [InlineData("window_handle")]
    public async Task AnAllowedWindow_PassesWhateverIsInFront(string alias)
    {
        var result = await Run("hotkey", new JsonObject { ["keys"] = "a", [alias] = Allowed }, foreground: Other);

        Assert.False(result.GuardViolation, result.ErrorMessage);
        Assert.Equal(ErrorCodes.WindowGone, result.ErrorCode); // from the tool: the window is made up
        Assert.Equal(0, _sent);
    }

    /// <summary>wgui-81n4n: the tool does not read these arguments, so its keys go to the window in front.</summary>
    [Theory]
    [InlineData("hotkey", "ref")]
    [InlineData("hotkey", "elementRef")]
    [InlineData("hotkey", "element")]
    [InlineData("hotkey", "sourceRef")]
    [InlineData("hotkey", "x,y")]
    [InlineData("HotKey", "ref")]
    [InlineData("shortcut", "ref")]
    [InlineData("press_key", "ref")]
    [InlineData("press_key", "x,y")]
    [InlineData("type_text", "sourceRef")]
    [InlineData("type_text", "x,y")]
    [InlineData("type_text", "startX,startY")]
    [InlineData("send_keys", "x,y")]
    public async Task KeysForTheWindowInFront_AreCheckedWhateverElseTheStepNames(string tool, string ignored)
    {
        foreach (var (window, process) in new[] { (Other, "other.exe"), (Restricted, "regedit.exe") })
        {
            var step = new JsonObject { ["keys"] = "a", ["key"] = "a", ["text"] = "a" };
            foreach (var name in ignored.Split(','))
                step[name] = ignored.Contains(',') ? 1 : RefIn(Allowed);
            AssertRefused(await Run(tool, step, foreground: window), process);
        }
    }

    [Fact]
    public async Task TextForAnElement_PassesWhateverIsInFront()
    {
        var result = await Run("type_text", new JsonObject { ["text"] = "a", ["ref"] = RefIn(Allowed) }, foreground: Other);

        Assert.False(result.GuardViolation, result.ErrorMessage);
        Assert.Equal(ErrorCodes.ElementNotFound, result.ErrorCode); // from the tool: the element is made up
        Assert.Equal(0, _sent);
    }

    [Fact]
    public async Task TwoAliasesThatDisagree_AreRefused()
    {
        var result = await Run("hotkey", new JsonObject { ["keys"] = "a", ["handle"] = Allowed, ["window_handle"] = Other });

        Assert.Equal(ErrorCodes.InvalidArgument, result.ErrorCode);
        Assert.Equal(0, _sent);
    }
}
