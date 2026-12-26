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
/// ADR-0003: what an action reports about the windows that opened and closed. Headless: the desktop, the clock and
/// SendInput are made up.
/// </summary>
public sealed class ActionEffectsTests : IDisposable
{
    private const nint Main = 0x7FFFFF01, Menu = 0x7FFFFF02, Dialog = 0x7FFFFF03, Other = 0x7FFFFF04;
    private readonly string _dir = Directory.CreateTempSubdirectory("wingui-effect-").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    /// <summary>A desktop whose windows depend on the time since the action. Before the action the time is -1.</summary>
    private sealed class Desktop
    {
        private readonly Func<long, DesktopView> _at;
        private long _now = -1;

        public int Looks { get; private set; }
        public Func<Exception?> OnLook { get; set; } = () => null;
        public Exception? Blocked { get; set; }

        public Desktop(Func<long, (nint[] Windows, nint Foreground)> at) => _at = t => new DesktopView(at(t).Windows, at(t).Foreground);

        public ActionEffects Effects => new()
        {
            Look = () =>
            {
                Looks++;
                return OnLook() is { } error ? throw error : _at(_now);
            },
            Describe = windows => windows.Distinct().ToDictionary(w => w, w => new EffectWindow((int)w, $"title {w:X} at {_now}", "app")),
            CheckDesktop = () => { if (Blocked is not null) throw Blocked; },
            NowMs = () => _now,
            Sleep = ms => _now += ms
        };

        public JsonNode Run(nint broughtToFront = 0, nint target = 0)
        {
            var effects = Effects;
            var before = effects.Start();
            _now = 0;
            if (broughtToFront != 0)
                ActionEffects.NoteBroughtToFront(broughtToFront);
            return Json(effects.Finish(before, target));
        }
    }

    private static JsonNode Json(object value) => JsonNode.Parse(ToolResponse.Serialize(value))!;

    private static int[] Handles(JsonNode? list) => list!.AsArray().Select(w => (int)w!["handle"]!).ToArray();

    [Fact]
    public void NothingChanges_WatchesTheWholeTime()
    {
        var effect = new Desktop(_ => ([Main, Other], Main)).Run();

        Assert.Equal("unchanged", (string)effect["windows"]!);
        Assert.Empty(effect["opened"]!.AsArray());
        Assert.Empty(effect["closed"]!.AsArray());
        Assert.False((bool)effect["foreground"]!["changed"]!);
        Assert.Equal(300, (int)effect["waitedMs"]!);
        Assert.Null(effect["truncated"]);
    }

    [Fact]
    public void AMenuThatClosesFirst_DoesNotHideTheDialogThatFollows()
    {
        var effect = new Desktop(t => t switch
        {
            < 20 => ([Menu, Main], Main),
            < 180 => ([Main], Main),
            _ => ([Dialog, Main], Dialog)
        }).Run();

        Assert.Equal("changed", (string)effect["windows"]!);
        Assert.Equal([(int)Dialog], Handles(effect["opened"]));
        Assert.Equal([(int)Menu], Handles(effect["closed"]));
        Assert.Equal($"title {Menu:X} at -1", (string)effect["closed"]![0]!["title"]!); // as it was before the action
        Assert.Equal("app", (string)effect["opened"]![0]!["processName"]!);
        Assert.Equal((int)Dialog, (int)effect["foreground"]!["handle"]!);
        Assert.True((bool)effect["foreground"]!["changed"]!);
        Assert.Equal(300, (int)effect["waitedMs"]!);
    }

    [Theory]
    [InlineData(275, 375)]
    [InlineData(250, 350)]
    [InlineData(200, 300)]
    [InlineData(301, 300)] // too late to be seen
    public void AChangeNearTheEnd_WatchesUntilItIsQuiet(int opensAt, int waited)
    {
        var effect = new Desktop(t => (t < opensAt ? [Main] : [Dialog, Main], Main)).Run();

        Assert.Equal(waited, (int)effect["waitedMs"]!);
        Assert.Equal(opensAt <= 300 ? "changed" : "unchanged", (string)effect["windows"]!);
    }

    [Fact]
    public void AWindowThatReplacesAnotherNearTheEnd_IsAChangeToo()
    {
        var effect = new Desktop(t => (t < 275 ? [Menu, Main] : [Dialog, Main], Main)).Run();

        Assert.Equal(375, (int)effect["waitedMs"]!);
    }

    [Fact]
    public void ADesktopThatNeverRests_IsWatchedForALimitedTime()
    {
        var effect = new Desktop(t => (t / 25 % 2 == 0 ? [Main] : [Dialog, Main], Main)).Run();

        Assert.Equal(600, (int)effect["waitedMs"]!);
    }

    [Fact]
    public void AWindowThatOpensAndClosesInBetween_IsNotListed()
    {
        var effect = new Desktop(t => (t is > 50 and < 150 ? [Dialog, Main] : [Main], Main)).Run();

        Assert.Equal("unchanged", (string)effect["windows"]!);
    }

    [Fact]
    public void ANewStackingOrder_IsNoChange()
    {
        var effect = new Desktop(t => (t < 0 ? [Main, Other] : [Other, Main], Main)).Run();

        Assert.Equal("unchanged", (string)effect["windows"]!);
    }

    [Theory]
    [InlineData(0x7FFFFF01, 0x7FFFFF04, 0, 0, true)] // another window took it
    [InlineData(0x7FFFFF01, 0x7FFFFF04, 0x7FFFFF04, 0, false)] // the server brought it to the front
    [InlineData(0x7FFFFF01, 0x7FFFFF04, 0, 0x7FFFFF04, false)] // the action was for it
    [InlineData(0x7FFFFF01, 0x7FFFFF01, 0, 0x7FFFFF04, false)] // the action was for it, and it stays in the background
    [InlineData(0x7FFFFF01, 0x7FFFFF01, 0x7FFFFF04, 0, true)] // the target closed, so the window before it is back in front
    [InlineData(0, 0x7FFFFF01, 0, 0, true)]
    public void Foreground_IsChangedWhenItIsNotAnExpectedWindow(int before, int after, int broughtToFront, int target, bool changed)
    {
        var effect = new Desktop(t => ([Main, Other], t < 0 ? before : after)).Run(broughtToFront, target);

        Assert.Equal(after, (int)effect["foreground"]!["handle"]!);
        Assert.Equal(changed, (bool)effect["foreground"]!["changed"]!);
        Assert.Equal("unchanged", (string)effect["windows"]!);
    }

    [Fact]
    public void WithoutAForegroundWindow_TheFieldIsNull()
    {
        var effect = new Desktop(t => ([Main], t < 0 ? Main : 0)).Run().AsObject();

        Assert.True(effect.ContainsKey("foreground"));
        Assert.Null(effect["foreground"]);
    }

    [Fact]
    public void WhatTheServerBroughtToTheFront_DoesNotCountForTheNextCall()
    {
        ActionEffects.NoteBroughtToFront(Other);

        Assert.True((bool)new Desktop(t => ([Main, Other], t < 0 ? Main : Other)).Run()["foreground"]!["changed"]!);
    }

    [Theory]
    [InlineData(10, false)]
    [InlineData(11, true)]
    public void AtMostTenWindowsAreListed(int count, bool truncated)
    {
        var many = Enumerable.Range(1, count).Select(i => (nint)(0x1000 + i)).ToArray();

        var opened = new Desktop(t => (t < 0 ? [] : many, 0)).Run();
        var closed = new Desktop(t => (t < 0 ? many : [], 0)).Run();

        Assert.Equal(many.Take(10).Select(w => (int)w), Handles(opened["opened"]));
        Assert.Equal(many.Take(10).Select(w => (int)w), Handles(closed["closed"]));
        Assert.Equal(truncated, opened["truncated"] is not null);
        Assert.Equal(truncated, closed["truncated"] is not null);
    }

    [Fact]
    public void AFailedLook_GivesUnknown()
    {
        var afterwards = new Desktop(_ => ([Main], Main));
        afterwards.OnLook = () => afterwards.Looks > 1 ? new InvalidOperationException("secret detail") : null;
        var first = new Desktop(_ => ([Main], Main)) { OnLook = () => new InvalidOperationException("secret detail") };
        var locked = new Desktop(_ => ([Main], Main)) { Blocked = new ToolException(ErrorCodes.SecureDesktop, "The secure desktop is active.") };

        foreach (var desktop in new[] { afterwards, first, locked })
        {
            var effect = desktop.Run().AsObject();
            Assert.Equal(["windows", "reason"], effect.Select(p => p.Key));
            Assert.Equal("unknown", (string)effect["windows"]!);
            Assert.DoesNotContain("secret", (string)effect["reason"]!);
        }
        Assert.Equal(1, first.Looks); // nothing to compare with, so no wait either
    }

    [Theory]
    [InlineData("tooltips_class32", true)]
    [InlineData("WindowsForms10.tooltips_class32.app.0.141b42a_r6_ad1", true)]
    [InlineData("SysShadow", true)]
    [InlineData("#32768", false)] // a menu
    [InlineData("#32770", false)] // a dialog
    [InlineData("", false)]
    public void TooltipsAndShadows_AreDecoration(string className, bool expected) =>
        Assert.Equal(expected, ActionEffects.IsDecoration(className));

    private static ToolService Service(ActionEffects effects, Func<uint> send, SnapshotSession session)
    {
        var windows = new WindowEnumerator();
        var input = new InputSimulator(events => send() == 0 ? 0u : (uint)events.Length) { Foreground = () => Main };
        return new ToolService(session, windows, new UiaSnapshotBuilder(),
            new PatternExecutor(input, windows) { FocusedElement = () => null }, input, new WindowCapture())
        {
            Foreground = () => Main,
            WindowUnder = (_, _) => Main,
            Effects = effects
        };
    }

    [Theory]
    [InlineData("click", """{ "x": 5, "y": 5 }""")]
    [InlineData("drag", """{ "startX": 5, "startY": 5, "endX": 6, "endY": 6 }""")]
    [InlineData("scroll", """{ "x": 5, "y": 5, "direction": "down" }""")]
    [InlineData("type_text", """{ "text": "a" }""")]
    [InlineData("hotkey", """{ "keys": "ctrl+a" }""")]
    [InlineData("press_key", """{ "key": "Tab" }""")]
    public async Task ActionsWithoutARef_ReportTheirEffect(string tool, string args)
    {
        var service = Service(new Desktop(t => ([Main], Main)).Effects, () => 1, new SnapshotSession(new SystemClock()));

        var result = Json(await ToolCatalogRegistry.ExecuteToolAsync(service, tool, JsonNode.Parse(args)!.AsObject()));

        Assert.Contains("\"effect\":{\"windows\":\"unchanged\"", result.ToJsonString());
    }

    /// <summary>Windows brings the window under the point to the front.</summary>
    [Theory]
    [InlineData("click", """{ "x": 5, "y": 5 }""", 0x7FFFFF01, false)]
    [InlineData("drag", """{ "startX": 5, "startY": 5, "endX": 6, "endY": 6 }""", 0x7FFFFF01, false)]
    [InlineData("click", """{ "x": 5, "y": 5 }""", 0x7FFFFF03, true)]
    [InlineData("drag", """{ "startX": 5, "startY": 5, "endX": 6, "endY": 6 }""", 0x7FFFFF03, true)]
    public async Task AClickAtAPoint_ExpectsTheWindowUnderIt(string tool, string args, int after, bool changed)
    {
        var front = Other;
        var service = Service(new Desktop(_ => ([Main, Other, Dialog], front)).Effects, () => { front = after; return 1; }, new SnapshotSession(new SystemClock()));

        var result = Json(await ToolCatalogRegistry.ExecuteToolAsync(service, tool, JsonNode.Parse(args)!.AsObject()));

        Assert.Contains($"\"changed\":{(changed ? "true" : "false")}", result.ToJsonString());
    }

    /// <summary>The button goes down in one window, and the element to drag to is in another one.</summary>
    [Fact]
    public void ADragFromAPointToAnotherWindow_ExpectsTheWindowItStartsIn()
    {
        var end = NativeMethods.GetDesktopWindow(); // stands for the window of the element; it always exists and has an area
        var session = new SnapshotSession(new SystemClock());
        session.RefTable.Add(new RefEntry { Ref = "w1e1", Hwnd = end, Element = null!, Bbox = new Bbox(2, 2, 4, 4), Source = "uia", Patterns = [], SnapshotId = Guid.Empty, Node = null! });
        var windows = new WindowEnumerator();
        var front = Other;
        var input = new InputSimulator(events => { front = Main; return (uint)events.Length; });
        var service = new ToolService(session, windows, new UiaSnapshotBuilder(), new PatternExecutor(input, windows) { TopWindowAt = (_, _) => end }, input, new WindowCapture())
        {
            WindowUnder = (_, _) => Main,
            Effects = new Desktop(_ => ([Main, Other], front)).Effects
        };

        var result = Json(service.Drag(null, 5, 5, "w1e1", null, null, "left", includeSnapshot: false));

        Assert.Equal((int)Main, (int)result["effect"]!["foreground"]!["handle"]!);
        Assert.False((bool)result["effect"]!["foreground"]!["changed"]!);
    }

    /// <summary>The action takes most of the limit, and the watch would go past it.</summary>
    [Fact]
    public async Task TheWatch_DoesNotTurnASlowActionIntoATimeout()
    {
        using var dispatcher = new UiaDispatcher(TimeSpan.FromSeconds(1));
        var effects = new ActionEffects { Look = () => new DesktopView([Main], Main), Describe = windows => windows.Distinct().ToDictionary(w => w, w => new EffectWindow((int)w, "", "app")), CheckDesktop = () => { } };
        var sent = 0;
        var service = Service(effects, () => { if (sent++ == 0) Thread.Sleep(800); return 1; }, new SnapshotSession(new SystemClock()));

        var result = Json(await dispatcher.InvokeAsync(() => service.Hotkey("ctrl+a", null, false)));

        Assert.True((int)result["effect"]!["waitedMs"]! >= 300);
    }

    [Fact]
    public async Task AnUnknownEffect_IsNoReasonToRepeatAStep()
    {
        var sent = 0;
        var session = new SnapshotSession(new SystemClock());
        var desktop = new Desktop(_ => ([Main], Main)) { OnLook = () => new InvalidOperationException() };
        var service = Service(desktop.Effects, () => { sent++; return 1; }, session);
        var provider = new WinGuiToolStepProvider(service, session, new WindowCapture())
        {
            OwnerOf = window => new WindowOwner((int)window, 1, "allowed.exe", "Test", "Test"),
            ForegroundOwner = () => new WindowOwner((int)Main, 1, "allowed.exe", "Test", "Test")
        };
        var engine = new ScenarioEngine([provider], new ScenarioEngineOptions { RunsDir = Path.Combine(_dir, "runs") });
        var file = Path.Combine(_dir, "key.scenario.yaml");
        File.WriteAllText(file, "scenario: key\ntarget: { processes: [allowed.exe] }\nsteps:\n  - hotkey: { keys: ctrl+a }\n    retry: { attempts: 3, backoffMs: [1, 1] }\n");

        var result = await engine.RunAsync(ScenarioLoader.Load(file), new ScenarioRunOptions { AllowWrites = true }, CancellationToken.None);

        Assert.True(result.Status == ScenarioStatus.Passed, result.ErrorMessage);
        Assert.Equal(1, sent);
        Assert.Contains("\"unknown\"", File.ReadAllText(result.ReceiptPath!));
    }

    [Fact]
    public void ASnapshotThatFailsAfterTheAction_StillReportsTheEffect()
    {
        var service = Service(new Desktop(t => (t < 0 ? [Main, Other] : [Other], Other)).Effects, () => 1, new SnapshotSession(new SystemClock()));

        var ex = Assert.Throws<ToolException>(() => service.Hotkey("alt+F4", null, includeSnapshot: true));

        Assert.Equal(ErrorCodes.WindowGone, ex.Error.Code);
        Assert.True(ex.Error.Details!["outcomeUnknown"] is true);
        var effect = Json(ex.Error.Details["effect"]!);
        Assert.Equal([(int)Main], Handles(effect["closed"]));
    }
}
