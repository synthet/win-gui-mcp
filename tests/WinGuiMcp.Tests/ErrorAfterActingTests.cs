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

    [Theory]
    [InlineData("abc", true)]
    [InlineData("", false)]
    public void Enter_ThatFailsAfterTheText_SaysThatItActed(string text, bool acted)
    {
        var ex = Assert.Throws<ToolException>(() => PatternExecutor.AfterText(text, () => throw new ToolException(ErrorCodes.SecureDesktop, "locked")));
        Assert.Equal(acted, ex.Error.Details?.GetValueOrDefault("outcomeUnknown") is true);
    }

    private static void AssertActed(ToolException ex, int count)
    {
        Assert.Equal(count, ex.Error.Details!["sentCount"]);
        Assert.Equal(count > 0, ex.Error.Details.GetValueOrDefault("outcomeUnknown") is true);
    }
}
