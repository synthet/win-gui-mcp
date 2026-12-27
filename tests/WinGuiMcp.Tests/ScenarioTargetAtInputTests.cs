using System.Text.Json.Nodes;
using WinGuiMcp.Action;
using WinGuiMcp.Capture;
using WinGuiMcp.Perception;
using WinGuiMcp.Platform;
using WinGuiMcp.Scenarios;
using WinGuiMcp.Session;
using WinGuiMcp.Tools;

namespace WinGuiMcp.Tests;

/// <summary>
/// A scenario checks its target before the step. The step may then wait for its turn, and another window can come to the
/// front meanwhile, so the window that really gets the input is checked too.
/// Headless: the windows are made up and SendInput is replaced.
/// </summary>
public sealed class ScenarioTargetAtInputTests
{
    private const int Allowed = 0x7FFFFF01, Other = 0x7FFFFF02;
    private int _sent;

    /// <summary>The check before the step sees the allowed window; <paramref name="atInput"/> is what is there when the tool runs.</summary>
    private async Task<StepResult> Run(string tool, string args, Func<nint> atInput, Func<nint, WindowOwner>? ownerOf = null,
        Func<nint, nint>? topLevel = null, ScenarioTarget? target = null)
    {
        var windows = new WindowEnumerator();
        var session = new SnapshotSession(new SystemClock());
        var input = new InputSimulator(events => { _sent++; return (uint)events.Length; }) { Foreground = atInput, WindowUnder = (_, _) => atInput() };
        using var dispatcher = new UiaDispatcher();
        var tools = new ToolService(session, windows, new UiaSnapshotBuilder(), new PatternExecutor(input, windows) { FocusedElement = () => null }, input, new WindowCapture(), dispatcher)
        {
            Foreground = atInput,
            WindowUnder = (_, _) => atInput(),
            Effects = new ActionEffects
            {
                Look = () => new DesktopView([Allowed], Allowed),
                Describe = all => all.Distinct().ToDictionary(w => w, w => new EffectWindow((int)w, "", "app")),
                CheckDesktop = () => { }
            }
        };
        var provider = new WinGuiToolStepProvider(tools, session, new WindowCapture())
        {
            OwnerOf = ownerOf ?? (window => Owner(window, window == Allowed ? "allowed.exe" : "other.exe")),
            TopLevel = topLevel ?? (window => window),
            OwnerAtPoint = (_, _) => new WindowOwner(Allowed, 1, "allowed.exe", "Test", "Test"),
            ForegroundOwner = () => new WindowOwner(Allowed, 1, "allowed.exe", "Test", "Test")
        };
        return await provider.ExecuteAsync(new StepInvocation(tool, JsonNode.Parse(args)!.AsObject(), false, target ?? new ScenarioTarget(["allowed.exe"], null), RunDir: ""), CancellationToken.None);
    }

    private static WindowOwner Owner(nint window, string process, string title = "Test") => new((int)window, 1, process, "Test", title);

    public static TheoryData<string, string> StepsWithoutAWindow => new()
    {
        { "hotkey", """{"keys":"ctrl+a"}""" },
        { "press_key", """{"key":"a"}""" },
        { "type_text", """{"text":"a"}""" },
        { "click", """{"x":5,"y":5}""" },
        { "scroll", """{"x":5,"y":5,"direction":"down"}""" },
        { "drag", """{"startX":5,"startY":5,"endX":6,"endY":6}""" }
    };

    [Theory]
    [MemberData(nameof(StepsWithoutAWindow))]
    public async Task AWindowThatComesUpAfterTheCheck_GetsNoInput(string tool, string args)
    {
        var result = await Run(tool, args, () => Other);

        Assert.True(result.ErrorCode == ScenarioErrorCodes.TargetNotAllowed, $"{result.ErrorCode}: {result.ErrorMessage}");
        Assert.True(result.GuardViolation);
        Assert.False(result.OutcomeUnknown);
        Assert.Contains("other.exe", result.ErrorMessage);
        Assert.Equal(0, _sent);
    }

    [Theory]
    [MemberData(nameof(StepsWithoutAWindow))]
    public async Task AnAllowedWindow_GetsTheInput(string tool, string args)
    {
        var result = await Run(tool, args, () => Allowed);

        Assert.True(result.Ok, $"{result.ErrorCode}: {result.ErrorMessage}");
        Assert.True(_sent > 0);
    }

    [Fact]
    public async Task AWindowThatComesUpBetweenTwoPresses_StopsTheRestAndSaysThatOneWasSent()
    {
        var result = await Run("press_key", """{"key":"a","count":3}""", () => _sent == 0 ? Allowed : Other);

        Assert.Equal(1, _sent);
        Assert.Equal(ScenarioErrorCodes.TargetNotAllowed, result.ErrorCode);
        Assert.True(result.GuardViolation); // so it is not retried
        Assert.True(result.OutcomeUnknown);
        Assert.Equal(1, (int)result.Output!["sentCount"]!);
    }

    /// <summary>The first click of a double click can bring another window up at that point.</summary>
    [Theory]
    [InlineData("allowed.exe", "sent 5, ")]
    [InlineData("other.exe", "sent 3, TargetNotAllowed")]
    [InlineData("regedit.exe", "sent 3, TargetNotAllowed")]
    public async Task AWindowThatComesUpBetweenTwoClicks_IsCheckedToo(string process, string expected)
    {
        var result = await Run("click", """{"x":5,"y":5,"clickCount":2}""", () => _sent < 3 /* move, down, up */ ? Allowed : Other,
            window => Owner(window, window == Allowed ? "allowed.exe" : process));

        Assert.Equal(expected, $"sent {_sent}, {result.ErrorCode}");
        Assert.Equal(!result.Ok, result.GuardViolation);
        Assert.Equal(!result.Ok, result.OutcomeUnknown);
    }

    /// <summary>A window can lie inside one of another process. One of the two must be allowed, and neither may be restricted.</summary>
    [Theory]
    [InlineData("allowed.exe", "other.exe", true)]
    [InlineData("other.exe", "allowed.exe", true)]
    [InlineData("other.exe", "other.exe", false)]
    [InlineData("allowed.exe", "regedit.exe", false)]
    [InlineData("regedit.exe", "allowed.exe", false)]
    public async Task AWindowInsideAnotherOne_IsCheckedWithIt(string inner, string outer, bool allowed)
    {
        const int child = 0x7FFFFF03;
        var result = await Run("click", """{"x":5,"y":5}""", () => child,
            window => Owner(window, window == child ? inner : outer), window => window == child ? Other : window);

        Assert.True(result.Ok == allowed, $"{result.ErrorCode}: {result.ErrorMessage}");
        Assert.Equal(allowed, _sent > 0);
        if (!allowed) Assert.Equal(ScenarioErrorCodes.TargetNotAllowed, result.ErrorCode);
    }

    /// <summary>A control often has no title, and then says nothing about whether the window around it is the right one.</summary>
    [Theory]
    [InlineData("", "Invoice 5", true)]
    [InlineData("", "Bank", false)]
    [InlineData("Invoice 5", "Bank", true)]
    [InlineData("Bank", "Invoice 5", true)]
    [InlineData("Bank", "Bank", false)]
    public async Task ATargetWithOnlyATitle_IsComparedWithTheOuterWindowWhenTheInnerOneHasNone(string inner, string outer, bool allowed)
    {
        const int child = 0x7FFFFF03;
        var result = await Run("click", """{"x":5,"y":5}""", () => child, window => Owner(window, "any.exe", window == child ? inner : outer),
            window => window == child ? Other : window, new ScenarioTarget([], "^(Invoice|Test)"));

        Assert.True(result.Ok == allowed, $"{result.ErrorCode}: {result.ErrorMessage}");
        Assert.Equal(allowed, _sent > 0);
        if (!allowed) Assert.Equal(ScenarioErrorCodes.TargetNotAllowed, result.ErrorCode);
    }

    [Fact]
    public async Task ATitleThatTheFirstPressChanges_DoesNotStopTheRest()
    {
        var result = await Run("press_key", """{"key":"a","count":3}""", () => Allowed,
            window => Owner(window, "allowed.exe", _sent == 0 ? "Untitled" : "*Untitled"), target: new ScenarioTarget([], "^(Test|Untitled)$"));

        Assert.True(result.Ok, $"{result.ErrorCode}: {result.ErrorMessage}");
        Assert.Equal(3, _sent);
    }

    /// <summary>The same when the focus is in another control by then, which is checked with the window around it.</summary>
    [Theory]
    [InlineData("any.exe", "sent 2, ")]
    [InlineData("regedit.exe", "sent 1, TargetNotAllowed")]
    public async Task ATitleThatTheFirstPressChanges_DoesNotStopTheRestInAnotherControl(string second, string expected)
    {
        const int first = 0x7FFFFF03, next = 0x7FFFFF04;
        var result = await Run("press_key", """{"key":"tab","count":2}""", () => _sent == 0 ? first : next,
            window => window == Allowed ? Owner(window, "any.exe", _sent == 0 ? "Untitled" : "*Untitled") : Owner(window, window == next ? second : "any.exe", ""),
            _ => Allowed, new ScenarioTarget([], "^(Test|Untitled)$"));

        Assert.Equal(expected, $"sent {_sent}, {result.ErrorCode}");
    }

    [Fact]
    public async Task NoWindowInFront_IsNotCalledAStaleHandle()
    {
        var result = await Run("press_key", """{"key":"a"}""", () => 0, window => window == 0 ? new WindowOwner(0, 0, "", "", "") : Owner(window, "allowed.exe"));

        Assert.Equal(0, _sent);
        Assert.False(result.Ok);
        Assert.DoesNotContain("stale", result.ErrorMessage);
    }

    /// <summary>The check belongs to the step, not to the server: a call from outside a scenario has no target.</summary>
    [Fact]
    public async Task ACallAfterAScenarioStep_IsNotChecked()
    {
        var checks = 0;
        using var dispatcher = new UiaDispatcher();
        await dispatcher.InvokeAsync(() => ToolService.WithTargetCheck(_ => checks++, () => 0));

        await dispatcher.InvokeAsync(() =>
        {
            var windows = new WindowEnumerator();
            var input = new InputSimulator(events => { _sent++; return (uint)events.Length; }) { Foreground = () => Other };
            var tools = new ToolService(new SnapshotSession(new SystemClock()), windows, new UiaSnapshotBuilder(), new PatternExecutor(input, windows), input, new WindowCapture(), dispatcher) { Foreground = () => Other };
            return tools.Hotkey("ctrl+a", null, includeSnapshot: false);
        });

        Assert.Equal(0, checks);
        Assert.Equal(1, _sent);
    }
}
