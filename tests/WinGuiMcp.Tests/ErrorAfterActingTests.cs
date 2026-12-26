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
/// wgui-2lfjv: an error that comes after the call has acted says so (outcomeUnknown), so nothing repeats the call.
/// Headless: no test here sends input, and the launched program opens no window.
/// </summary>
public sealed class ErrorAfterActingTests : IDisposable
{
    private const nint Target = 0x1000;
    private const nint Thief = 0x2000;

    private readonly string _dir = Directory.CreateTempSubdirectory("wingui-acted-").FullName;

    public ErrorAfterActingTests() => UiaWarmUp.Once();

    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public async Task LaunchWithoutAWindow_IsNotRepeatedByAScenario()
    {
        var windows = new WindowEnumerator();
        var session = new SnapshotSession(new SystemClock());
        var capture = new WindowCapture();
        var tools = new ToolService(session, windows, new UiaSnapshotBuilder(), new PatternExecutor(new InputSimulator(), windows), new InputSimulator(), capture);
        var engine = new ScenarioEngine([new WinGuiToolStepProvider(tools, session, capture)], new ScenarioEngineOptions { RunsDir = Path.Combine(_dir, "runs") });
        var file = Path.Combine(_dir, "launch.scenario.yaml");
        // rundll32 without arguments exits at once.
        File.WriteAllText(file, "scenario: launch\nsteps:\n  - launch_app: { path: rundll32.exe, waitForWindowMs: 0 }\n    retry: { attempts: 3, backoffMs: [1, 1] }\n");

        var result = await engine.RunAsync(ScenarioLoader.Load(file), new ScenarioRunOptions { AllowWrites = true }, CancellationToken.None);

        Assert.Equal(ErrorCodes.Timeout, result.ErrorCode);
        Assert.Null(JsonNode.Parse(File.ReadAllText(result.ReceiptPath!))!["steps"]![0]!["retries"]);
        Assert.True(result.OutcomeUnknown);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    public void PressKey_SaysWhetherItActed(int pressed)
    {
        var sent = 0;
        var ex = Assert.Throws<ToolException>(() =>
            ToolService.SendToVerifiedWindow(3, Target, () => sent < pressed ? Target : Thief, _ => { }, _ => sent++));
        AssertActed(ex, pressed);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(0)]
    public void TypeText_ThatLosesTheForeground_SaysWhetherItActed(int typed)
    {
        var sent = "";
        var ex = Assert.Throws<ToolException>(() =>
            InputSimulator.TypeCharacters("abc", Target, () => sent.Length < typed ? Target : Thief, ch => sent += ch));
        Assert.Equal("abc"[..typed], sent);
        Assert.Equal((int)Thief, ex.Error.Details!["foregroundHwnd"]);
        AssertActed(ex, typed);
    }

    [Fact]
    public void TypeText_ThatFailsToSendACharacter_SaysThatItActed()
    {
        // For example when the workstation is locked in the middle of the text.
        var sent = "";
        var ex = Assert.Throws<ToolException>(() => InputSimulator.TypeCharacters("abc", null, () => Target,
            ch => sent += ch == 'c' ? throw new ToolException(ErrorCodes.SecureDesktop, "locked") : ch));
        Assert.Equal("ab", sent);
        Assert.Equal(ErrorCodes.SecureDesktop, ex.Error.Code);
        AssertActed(ex, 2);
    }

    /// <summary>Runs the real type_text into the foreground window with a send that fails at the given input: Ctrl+A, a, b, Enter.</summary>
    [Theory]
    [InlineData(1, false)]
    [InlineData(2, true)]
    [InlineData(3, true)]
    [InlineData(4, true)]
    public void TypeText_SaysWhetherItActed_WhereverSendingFails(int failsAt, bool acted)
    {
        var inputs = 0;
        var executor = new PatternExecutor(new InputSimulator(events => ++inputs == failsAt ? 0u : (uint)events.Length) { Foreground = () => Target }, new WindowEnumerator());
        var ex = Assert.Throws<ToolException>(() => executor.TypeText(null, "ab", clearFirst: true, submit: true));
        Assert.Equal(failsAt, inputs);
        Assert.Equal(acted, ex.Error.Details?.GetValueOrDefault("outcomeUnknown") is true);
    }

    [Theory]
    [InlineData("auto")]
    [InlineData("pattern")]
    public async Task TypeText_WhenEnterFailsAfterTheValueWasSet_SaysThatItActed(string method)
    {
        using var edit = new UiaRecoveryTests.HiddenWindow(pumpsMessages: true, className: "EDIT");
        var inputs = 0;
        using var worker = new UiaDispatcher();
        var service = CreateForElement(_ => { inputs++; return 0; }, hasFocus: true);
        var target = await worker.InvokeAsync(() => service.Snapshot((int)edit.Handle, "window", "control", includeOffscreen: true).Tree.Ref);

        var before = WindowEnumerator.GetWindowTitle(edit.Handle);

        var ex = await Assert.ThrowsAsync<ToolException>(() => worker.InvokeAsync(() => service.TypeText("new", target, false, submit: true, false, method, append: true)));

        Assert.Equal(before + "new", WindowEnumerator.GetWindowTitle(edit.Handle));
        Assert.Equal(1, inputs); // Enter only: the text is not typed as well
        Assert.True(ex.Error.Details!["outcomeUnknown"] is true);
    }

    [Fact]
    public async Task TypeText_WhenTheFocusClickDoesNotHelp_SaysThatItActed()
    {
        using var edit = new UiaRecoveryTests.HiddenWindow(pumpsMessages: true, className: "EDIT");
        var inputs = 0;
        using var worker = new UiaDispatcher();
        var service = CreateForElement(events => { inputs++; return (uint)events.Length; }, hasFocus: false, edit.Handle);
        var target = await worker.InvokeAsync(() => service.Snapshot((int)edit.Handle, "window", "control", includeOffscreen: true).Tree.Ref);

        var ex = await Assert.ThrowsAsync<ToolException>(() => worker.InvokeAsync(() => service.TypeText("new", target, false, false, false, "keyboard")));

        Assert.Equal(ErrorCodes.FocusFailed, ex.Error.Code);
        Assert.Equal(3, inputs); // move, button down, button up
        Assert.True(ex.Error.Details!["outcomeUnknown"] is true);
    }

    [Theory]
    [InlineData("press_key")]
    [InlineData("type_text")]
    [InlineData("click")]
    public async Task IncludeSnapshotWithoutARef_ReturnsTheWindowThatGotTheInput(string tool)
    {
        using var edit = new UiaRecoveryTests.HiddenWindow(pumpsMessages: true, className: "EDIT");
        using var worker = new UiaDispatcher();
        var windows = new WindowEnumerator();
        var input = new InputSimulator(inputs => (uint)inputs.Length) { Foreground = () => edit.Handle };
        var service = new ToolService(new SnapshotSession(new SystemClock()), windows, new UiaSnapshotBuilder(), new PatternExecutor(input, windows) { FocusedElement = () => null }, input, new WindowCapture())
        {
            Foreground = () => edit.Handle,
            WindowUnder = (_, _) => edit.Handle
        };

        var result = Assert.IsType<Dictionary<string, object?>>(await worker.InvokeAsync(() => tool switch
        {
            "press_key" => service.PressKey("Tab", null, 1, includeSnapshot: true),
            "type_text" => service.TypeText("a", null, false, false, includeSnapshot: true),
            _ => service.Click(null, 5, 5, "left", 1, includeSnapshot: true)
        }));

        var snapshot = Assert.IsType<SnapshotEnvelope>(result["snapshotDelta"]);
        Assert.Equal((int)edit.Handle, snapshot.Handle);
        Assert.Equal("Edit", await worker.InvokeAsync(() => service.GetProperties(snapshot.Tree.Ref).Role)); // the new ref works
    }

    /// <summary>For example Next in a wizard: the button goes away, its window stays.</summary>
    [Theory]
    [InlineData("click")]
    [InlineData("scroll")]
    [InlineData("drag")]
    public async Task WhenTheInputDestroysTheControlUnderThePoint_TheSnapshotShowsItsWindow(string tool)
    {
        using var window = new UiaRecoveryTests.HiddenWindow(pumpsMessages: true);
        using var control = new UiaRecoveryTests.HiddenWindow(pumpsMessages: true, parent: window.Handle);
        using var worker = new UiaDispatcher();
        var windows = new WindowEnumerator();
        var input = new InputSimulator(events => { control.Dispose(); return (uint)events.Length; });
        var service = new ToolService(new SnapshotSession(new SystemClock()), windows, new UiaSnapshotBuilder(), new PatternExecutor(input, windows), input, new WindowCapture())
        {
            WindowUnder = (_, _) => control.Handle
        };

        var result = Assert.IsType<Dictionary<string, object?>>(await worker.InvokeAsync(() => tool switch
        {
            "click" => service.Click(null, 5, 5, "left", 1, includeSnapshot: true),
            "scroll" => service.Scroll(null, 5, 5, "down", 1, includeSnapshot: true),
            _ => service.Drag(null, 5, 5, null, 6, 6, "left", includeSnapshot: true)
        }));

        Assert.Equal((int)window.Handle, Assert.IsType<SnapshotEnvelope>(result["snapshotDelta"]).Handle);
    }

    [Theory]
    [InlineData("click")]
    [InlineData("scroll")]
    [InlineData("drag from")]
    [InlineData("drag to")]
    public void AProtectedControlUnderThePoint_GetsNoInput(string tool)
    {
        using var window = new UiaRecoveryTests.HiddenWindow(pumpsMessages: true);
        using var control = new UiaRecoveryTests.HiddenWindow(pumpsMessages: true, parent: window.Handle);
        var sent = 0;
        var windows = new WindowEnumerator();
        var input = new InputSimulator(events => { sent++; return (uint)events.Length; });
        // Only the control is protected, not its window.
        var service = new ToolService(new SnapshotSession(new SystemClock()), windows, new UiaSnapshotBuilder(), new PatternExecutor(input, windows), input, new WindowCapture(),
            protectedWindows: new ProtectedWindows(new Dictionary<nint, string> { [control.Handle] = ProtectedWindows.ReasonHostWindow }, [], h => h == control.Handle ? window.Handle : h, _ => ""))
        {
            WindowUnder = (x, _) => x == 5 ? control.Handle : window.Handle
        };

        var ex = Assert.Throws<ToolException>(() => tool switch
        {
            "click" => service.Click(null, 5, 5, "left", 1, includeSnapshot: false),
            "scroll" => service.Scroll(null, 5, 5, "down", 1, includeSnapshot: false),
            "drag from" => service.Drag(null, 5, 5, null, 6, 6, "left", includeSnapshot: false),
            _ => service.Drag(null, 6, 6, null, 5, 5, "left", includeSnapshot: false)
        });

        Assert.Equal(ErrorCodes.TargetNotAllowed, ex.Error.Code);
        Assert.Equal(0, sent);
    }

    /// <summary>Nothing reaches the desktop: <paramref name="send"/> replaces SendInput, and the window is not brought to the front.</summary>
    private static ToolService CreateForElement(Func<NativeMethods.INPUT[], uint> send, bool hasFocus, nint window = 0)
    {
        var windows = new WindowEnumerator();
        var input = new InputSimulator(send);
        var executor = new PatternExecutor(input, windows) { HasFocus = _ => hasFocus, BringToFront = _ => { }, TopWindowAt = (_, _) => window };
        return new ToolService(new SnapshotSession(new SystemClock()), windows, new UiaSnapshotBuilder(), executor, input, new WindowCapture());
    }

    private static void AssertActed(ToolException ex, int count)
    {
        Assert.Equal(count, ex.Error.Details!["sentCount"]);
        Assert.Equal(count > 0, ex.Error.Details.GetValueOrDefault("outcomeUnknown") is true);
    }
}
