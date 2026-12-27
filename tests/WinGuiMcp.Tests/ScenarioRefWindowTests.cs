using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using FlaUI.Core.AutomationElements;
using FlaUI.UIA3;
using Interop.UIAutomationClient;
using WinGuiMcp.Action;
using WinGuiMcp.Capture;
using WinGuiMcp.Overlay;
using WinGuiMcp.Perception;
using WinGuiMcp.Platform;
using WinGuiMcp.Scenarios;
using WinGuiMcp.Session;
using WinGuiMcp.Tools;
using ClassicApp = WinGuiMcp.Tests.SetValueClassicWindowTests.ClassicApp;
using ComStub = WinGuiMcp.Tests.RepeatedInputTests.ComStub;

namespace WinGuiMcp.Tests;

/// <summary>
/// wgui-p34k4: a ref is filed under the window of the snapshot, but its element can be in another one, which the scenario
/// may not use. Headless: the windows are made up, and every call fails as soon as it acts.
/// </summary>
public sealed class ScenarioRefWindowTests : IDisposable
{
    private const nint Outer = 0x7FFFFF01, Inner = 0x7FFFFF02;

    private readonly UIA3Automation _automation = new();
    private readonly Recorder _indicator = new();

    public ScenarioRefWindowTests() => UiaWarmUp.Once();

    public void Dispose() => _automation.Dispose();

    /// <summary>A mark appears after the checks and before the action.</summary>
    private sealed class Recorder : IActionIndicator
    {
        public int Marks { get; private set; }
        public void Show(ActionMark mark) => Marks++;
    }

    public static TheoryData<string, string> Steps => new()
    {
        { "click", """{"ref":"w1e1"}""" },
        { "scroll", """{"ref":"w1e1","direction":"down"}""" },
        { "type_text", """{"ref":"w1e1","text":"a"}""" },
        { "set_value", """{"ref":"w1e1","value":"a"}""" },
        { "toggle", """{"ref":"w1e1"}""" },
        { "select", """{"ref":"w1e1"}""" },
        { "expand", """{"ref":"w1e1"}""" },
        { "collapse", """{"ref":"w1e1"}""" },
        { "drag", """{"sourceRef":"w1e1","targetRef":"w1e2"}""" },
        { "drag", """{"sourceRef":"w1e2","targetRef":"w1e1"}""" }
    };

    /// <summary>
    /// Both refs are filed under the outer window, which belongs to allowed.exe. The element of w1e1 is in <paramref name="window"/>,
    /// that of w1e2 is in the outer window.
    /// </summary>
    private async Task<StepResult> Run(string tool, string args, string innerProcess, nint window = Inner, bool isChild = false)
    {
        long clock = 0;
        var inner = Element();
        var session = new SnapshotSession(new SystemClock()) { IsOpen = _ => true };
        Assert.Equal(1, session.RegisterWindow(Outer));
        session.RefTable.Add(Entry("w1e1", inner));
        session.RefTable.Add(Entry("w1e2", Element()));
        var windows = new WindowEnumerator();
        var input = new InputSimulator(events => (uint)events.Length);
        var executor = new PatternExecutor(input, windows)
        {
            BringToFront = _ => throw new NotSupportedException("the action has started"),
            FocusedElement = () => null,
            HandleOf = e => ReferenceEquals(e, inner) ? window : Outer
        };
        using var dispatcher = new UiaDispatcher();
        var tools = new ToolService(session, windows, new UiaSnapshotBuilder(), executor, input, new WindowCapture(), dispatcher, indicator: _indicator)
        {
            WindowArea = _ => new ScreenRect(1, 2, 300, 400),
            Effects = new ActionEffects { Look = () => new DesktopView([Outer], Outer), CheckDesktop = () => { }, NowMs = () => clock, Sleep = ms => clock += ms }
        };
        var provider = new WinGuiToolStepProvider(tools, session, new WindowCapture())
        {
            OwnerOf = w => w == 0 ? new WindowOwner(0, 0, "", "", "") : new WindowOwner((int)w, 1, w == Inner ? innerProcess : "allowed.exe", "Test", "Test"),
            TopLevel = w => isChild && w == Inner ? Outer : w
        };
        return await provider.ExecuteAsync(new StepInvocation(tool, JsonNode.Parse(args)!.AsObject(), false, new ScenarioTarget(["allowed.exe"], null), RunDir: ""), CancellationToken.None);
    }

    private AutomationElement Element() =>
        new(new UIA3FrameworkAutomationElement(_automation, ComStub.Create<IUIAutomationElement>((method, _) => throw new NotSupportedException(method))));

    private static RefEntry Entry(string name, AutomationElement element) => new()
    {
        Ref = name, Hwnd = Outer, Element = element, Bbox = new Bbox(10, 20, 30, 40), Source = "uia", Patterns = [], SnapshotId = Guid.Empty, Node = null!
    };

    [Theory]
    [MemberData(nameof(Steps))]
    public async Task AnElementInAWindowThatIsNotAllowed_IsRefused(string tool, string args)
    {
        var result = await Run(tool, args, "other.exe");

        Assert.Equal(0, _indicator.Marks);
        Assert.True(result.ErrorCode == ScenarioErrorCodes.TargetNotAllowed, $"{result.ErrorCode}: {result.ErrorMessage}");
        Assert.True(result.GuardViolation);
        Assert.Contains("other.exe", result.ErrorMessage);
    }

    [Theory]
    [MemberData(nameof(Steps))]
    public async Task AnElementInAnotherAllowedWindow_IsActedOn(string tool, string args)
    {
        var result = await Run(tool, args, "allowed.exe");

        Assert.True(_indicator.Marks == 1, $"{result.ErrorCode}: {result.ErrorMessage}");
    }

    /// <summary>As for a point: of a window and the one around it, one must be allowed and neither may be restricted.</summary>
    [Theory]
    [InlineData("other.exe", true)]
    [InlineData("regedit.exe", false)]
    public async Task AnElementInAChildWindow_IsCheckedWithTheWindowAroundIt(string process, bool allowed)
    {
        var result = await Run("click", """{"ref":"w1e1"}""", process, isChild: true);

        Assert.True(_indicator.Marks == (allowed ? 1 : 0), $"{result.ErrorCode}: {result.ErrorMessage}");
        Assert.Equal(!allowed, result.ErrorCode == ScenarioErrorCodes.TargetNotAllowed);
    }

    /// <summary>Some applications do not tell which window an element is in. Then only the window of the ref counts.</summary>
    [Fact]
    public async Task AnElementWithoutAKnownWindow_IsActedOn()
    {
        var result = await Run("click", """{"ref":"w1e1"}""", "other.exe", window: 0);

        Assert.True(_indicator.Marks == 1, $"{result.ErrorCode}: {result.ErrorMessage}");
    }
}

/// <summary>The same with the windows of two real processes. Build server only: it opens them.</summary>
[Collection("CursorOverlayWindow")]
public sealed class ScenarioRefRealWindowTests : IDisposable
{
    private const string List = "raw list";

    private readonly SnapshotSession _session = new(new SystemClock());
    private readonly UiaSnapshotBuilder _snapshots = new();

    public void Dispose() => _snapshots.Dispose();

    /// <param name="relation">How the window of pwsh.exe belongs to that of powershell.exe, of which the snapshot is.</param>
    /// <param name="process">What the scenario sees as its process. A restricted application is never opened.</param>
    [BuildServerTheory]
    [InlineData("owned", "pwsh.exe", "powershell.exe", false)]
    [InlineData("owned", "pwsh.exe", "powershell.exe,pwsh.exe", true)]
    [InlineData("child", "regedit.exe", "powershell.exe", false)]
    [InlineData("child", "pwsh.exe", "powershell.exe", true)]
    public async Task AStepByRef_ChecksTheWindowOfTheElement(string relation, string process, string allowed, bool acts)
    {
        using var inner = new ClassicApp("pwsh.exe", "WinGuiMcp inner window");
        using var outer = new ClassicApp("powershell.exe", "WinGuiMcp outer window");
        var list = inner.Controls[List];
        inner.Open(List); // chooses "alpha"
        inner.Close(List);
        if (relation == "child")
            SetParent(inner.Window, outer.Window);
        else
            SetWindowLongPtrW(inner.Window, -8 /* GWLP_HWNDPARENT: the owner */, outer.Window);

        var windows = new WindowEnumerator();
        var input = new InputSimulator();
        using var dispatcher = new UiaDispatcher();
        var tools = new ToolService(_session, windows, _snapshots, new PatternExecutor(input, windows), input, new WindowCapture(), dispatcher);
        var provider = new WinGuiToolStepProvider(tools, _session, new WindowCapture())
        {
            OwnerOf = window => WindowOwnership.Describe(window) is var owner && NativeMethods.GetWindowThreadProcessId(window, out var pid) != 0
                && NativeMethods.GetWindowThreadProcessId(inner.Window, out var innerPid) != 0 && pid == innerPid ? owner with { ProcessName = process } : owner
        };

        var reference = await dispatcher.InvokeAsync(() =>
        {
            var snapshot = tools.Snapshot((int)outer.Window, "window", "control", includeOffscreen: true);
            return All(snapshot.Tree).FirstOrDefault(n =>
                _session.RefTable.Resolve(n.Ref, Guid.Parse(snapshot.SnapshotId)).Element.Properties.NativeWindowHandle.ValueOrDefault == list)?.Ref;
        });
        var outcome = "not in the snapshot";
        if (reference is not null)
        {
            var result = await provider.ExecuteAsync(new StepInvocation("set_value", new JsonObject { ["ref"] = reference, ["value"] = "beta" }, false,
                new ScenarioTarget(allowed.Split(','), null), RunDir: ""), CancellationToken.None);
            outcome = result.Ok ? "changed it" : result.ErrorCode!;
        }

        Assert.Equal(acts ? "changed it; shows beta" : $"{ScenarioErrorCodes.TargetNotAllowed}; shows alpha", $"{outcome}; shows {ClassicApp.Shown(list)}");
    }

    private static IEnumerable<UemNode> All(UemNode node) => (node.Children ?? []).SelectMany(All).Prepend(node);

    [DllImport("user32.dll")]
    private static extern nint SetParent(nint window, nint parent);

    [DllImport("user32.dll")]
    private static extern nint SetWindowLongPtrW(nint window, int index, nint value);
}
