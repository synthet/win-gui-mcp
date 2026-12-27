using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using FlaUI.Core.AutomationElements;
using FlaUI.UIA3;
using Interop.UIAutomationClient;
using WinGuiMcp.Action;
using WinGuiMcp.Capture;
using WinGuiMcp.Common;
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
    private readonly UiaDispatcher _dispatcher = new();
    private int _asked;

    public ScenarioRefWindowTests() => UiaWarmUp.Once();

    public void Dispose()
    {
        _dispatcher.Dispose();
        _automation.Dispose();
    }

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
    private Task<StepResult> Run(string tool, string args, string innerProcess, nint window = Inner, bool isChild = false, string innerTitle = "Test", ScenarioTarget? target = null) =>
        Provider(innerProcess, window, isChild, innerTitle).ExecuteAsync(
            new StepInvocation(tool, JsonNode.Parse(args)!.AsObject(), false, target ?? new ScenarioTarget(["allowed.exe"], null), RunDir: ""), CancellationToken.None);

    private WinGuiToolStepProvider Provider(string innerProcess, nint window = Inner, bool isChild = false, string innerTitle = "Test", ProtectedWindows? protectedWindows = null, string outerProcess = "allowed.exe")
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
            HandleOf = e =>
            {
                if (!ReferenceEquals(e, inner))
                    return Outer;
                _asked++;
                return window;
            }
        };
        var tools = new ToolService(session, windows, new UiaSnapshotBuilder(), executor, input, new WindowCapture(), _dispatcher, protectedWindows, _indicator)
        {
            WindowArea = _ => new ScreenRect(1, 2, 300, 400),
            Effects = new ActionEffects { Look = () => new DesktopView([Outer], Outer), CheckDesktop = () => { }, NowMs = () => clock, Sleep = ms => clock += ms }
        };
        return new WinGuiToolStepProvider(tools, session, new WindowCapture())
        {
            OwnerOf = w => w == 0 ? new WindowOwner(0, 0, "", "", "")
                : w == Inner ? new WindowOwner((int)w, 1, innerProcess, "Test", innerTitle) : new WindowOwner((int)w, 1, w == Outer ? outerProcess : "allowed.exe", "Test", "Test"),
            OwnerAtPoint = (_, _) => new WindowOwner((int)Outer, 1, "allowed.exe", "Test", "Test"),
            TopLevel = w => isChild && w == Inner ? Outer : w
        };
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

    /// <summary>The first check, of a window that the step names itself, by the same rule. The window does not exist, so an allowed step fails later.</summary>
    [Theory]
    [InlineData("other.exe", true, "allowed.exe", true)]
    [InlineData("other.exe", false, "allowed.exe", false)]
    [InlineData("regedit.exe", true, "allowed.exe", false)]
    [InlineData("allowed.exe", true, "regedit.exe", false)]
    public async Task AWindowNamedByItsHandle_IsCheckedWithTheWindowAroundIt(string process, bool isChild, string around, bool allowed)
    {
        foreach (var tool in new[] { "focus_window", "click" })
        {
            var args = tool == "click" ? $$"""{"handle":{{Inner}},"x":1,"y":1}""" : $$"""{"handle":{{Inner}}}""";
            var result = await Provider(process, isChild: isChild, outerProcess: around).ExecuteAsync(
                new StepInvocation(tool, JsonNode.Parse(args)!.AsObject(), false, new ScenarioTarget(["allowed.exe"], null), RunDir: ""), CancellationToken.None);

            Assert.False(result.Ok);
            Assert.True(allowed == (result.ErrorCode == ErrorCodes.WindowGone), $"{tool}: {result.ErrorCode}: {result.ErrorMessage}");
            Assert.Equal(!allowed, result.GuardViolation);
        }
    }

    /// <summary>Some applications do not tell which window an element is in. Then only the window of the ref counts.</summary>
    [Fact]
    public async Task AnElementWithoutAKnownWindow_IsActedOn()
    {
        var result = await Run("click", """{"ref":"w1e1"}""", "other.exe", window: 0);

        Assert.True(_indicator.Marks == 1, $"{result.ErrorCode}: {result.ErrorMessage}");
    }

    /// <summary>A window that is owned must have a title that fits. A child window counts with the window around it.</summary>
    [Theory]
    [InlineData("Test 2", false, true)]
    [InlineData("Bank", false, false)]
    [InlineData("Bank", true, true)]
    public async Task ATargetWithOnlyATitle_AppliesToTheWindowOfTheElement(string title, bool isChild, bool allowed)
    {
        var result = await Run("click", """{"ref":"w1e1"}""", "any.exe", isChild: isChild, innerTitle: title, target: new ScenarioTarget([], "^Test"));

        Assert.True(_indicator.Marks == (allowed ? 1 : 0), $"{result.ErrorCode}: {result.ErrorMessage}");
        Assert.Equal(!allowed, result.ErrorCode == ScenarioErrorCodes.TargetNotAllowed);
    }

    /// <summary>Another try would meet the same window, so the run stops at the first one.</summary>
    [Theory]
    [InlineData("the target", "other.exe")]
    [InlineData("protection", "allowed.exe")]
    public async Task ARefusedStep_EndsTheRunAsBlocked(string by, string process)
    {
        var dir = Directory.CreateTempSubdirectory("wingui-scn-").FullName;
        try
        {
            var path = Path.Combine(dir, "ref.scenario.yaml");
            File.WriteAllText(path, "scenario: ref\ntarget: { processes: [allowed.exe] }\nsteps:\n  - click: { ref: w1e1 }\n    retry: { attempts: 3, backoffMs: [1, 1] }\n");
            var options = new ScenarioEngineOptions { RunsDir = Path.Combine(dir, "runs") };
            options.ScenarioRoots.Add(dir);
            var protectedWindows = by == "protection"
                ? new ProtectedWindows(new Dictionary<nint, string> { [Inner] = ProtectedWindows.ReasonConfigured }, [], h => h, _ => "") { Parent = _ => 0 } : null;

            var outcome = await new ScenarioEngine([Provider(process, protectedWindows: protectedWindows)], options)
                .RunAsync(ScenarioLoader.Load(path), new ScenarioRunOptions { AllowWrites = true }, CancellationToken.None);

            Assert.Equal((ScenarioStatus.Blocked, 2, ScenarioErrorCodes.TargetNotAllowed), (outcome.Status, outcome.ExitCode, outcome.ErrorCode));
            Assert.Equal((1, 0), (_asked, _indicator.Marks));
        }
        finally { Directory.Delete(dir, true); }
    }
}

/// <summary>The same with the windows of two real processes. Build server only: it opens them.</summary>
[Collection("CursorOverlayWindow")]
public sealed class ScenarioRefRealWindowTests : IDisposable
{
    private const string List = "raw list", Field = "forms multiline";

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

        using var dispatcher = new UiaDispatcher();
        var tools = Tools(dispatcher);
        var provider = Provider(tools, window => NativeMethods.GetWindowThreadProcessId(window, out var pid) != 0
            && NativeMethods.GetWindowThreadProcessId(inner.Window, out var innerPid) != 0 && pid == innerPid, process);

        var reference = await dispatcher.InvokeAsync(() =>
        {
            var snapshot = tools.Snapshot((int)outer.Window, "window", "control", includeOffscreen: true);
            return All(snapshot.Tree).FirstOrDefault(n =>
                _session.RefTable.Resolve(n.Ref, Guid.Parse(snapshot.SnapshotId)).Element.Properties.NativeWindowHandle.ValueOrDefault == list)?.Ref;
        });
        var outcome = "not in the snapshot";
        if (reference is not null)
        {
            var result = await Step(provider, "set_value", new JsonObject { ["ref"] = reference, ["value"] = "beta" }, allowed);
            outcome = result.Ok ? "changed it" : result.ErrorCode!;
        }

        Assert.Equal(acts ? "changed it; shows beta" : $"{ScenarioErrorCodes.TargetNotAllowed}; shows alpha", $"{outcome}; shows {ClassicApp.Shown(list)}");
    }

    /// <summary>
    /// The scenario may use the window of the step, but the mouse or the keys reach a control inside it. When only that control
    /// belongs to another application, the input has to arrive. Otherwise the test would not show that it can.
    /// </summary>
    [BuildServerTheory]
    [InlineData("click", "regedit.exe", false)]
    [InlineData("click", "other.exe", true)]
    [InlineData("drag", "regedit.exe", false)]
    [InlineData("drag", "other.exe", true)]
    [InlineData("scroll", "regedit.exe", false)]
    [InlineData("scroll", "other.exe", true)]
    [InlineData("type_text", "regedit.exe", false)]
    [InlineData("type_text", "other.exe", true)]
    [InlineData("type_text by handle", "regedit.exe", false)]
    [InlineData("type_text by handle", "other.exe", true)]
    [InlineData("press_key", "regedit.exe", false)]
    [InlineData("press_key", "other.exe", true)]
    public async Task InputThatReachesAControlOfAnotherApplication_IsChecked(string way, string process, bool arrives)
    {
        using var app = new ClassicApp("powershell.exe");
        var mouse = way is "click" or "drag" or "scroll";
        var control = mouse ? List : Field;
        var inner = app.Controls[control];
        if (mouse)
        {
            app.Open(List); // chooses "alpha"
            app.Close(List);
            ProtectedChildInputTests.PutInTheMiddle(inner, app.Window);
        }
        ProtectedChildInputTests.Focus(_snapshots, app, control);
        using var dispatcher = new UiaDispatcher();
        var tools = Tools(dispatcher);
        var provider = Provider(tools, window => window == inner, process);
        var window = await dispatcher.InvokeAsync(() => tools.Snapshot((int)app.Window, "window", "control", includeOffscreen: true).Tree.Ref);

        var result = await Step(provider, way.Split(' ')[0], way switch
        {
            "click" => new JsonObject { ["ref"] = window },
            "drag" => new JsonObject { ["sourceRef"] = window, ["targetRef"] = window },
            "scroll" => new JsonObject { ["ref"] = window, ["direction"] = "down" },
            "type_text" => new JsonObject { ["ref"] = window, ["text"] = "x" },
            "type_text by handle" => new JsonObject { ["handle"] = (int)app.Window, ["text"] = "x" },
            _ => new JsonObject { ["handle"] = (int)app.Window, ["key"] = "x" }
        }, "powershell.exe");
        var reached = SpinWait.SpinUntil(() => way switch
        {
            "click" or "drag" => SendMessageW(inner, 0x157 /* CB_GETDROPPEDSTATE */, 0, 0) != 0,
            "scroll" => ClassicApp.Shown(inner) != "alpha",
            _ => ClassicApp.Shown(inner) == "x"
        }, TimeSpan.FromSeconds(arrives ? 5 : 2));

        Assert.Equal(arrives ? "sent; reached" : $"{ScenarioErrorCodes.TargetNotAllowed}; not reached",
            $"{(result.Ok ? "sent" : result.ErrorCode)}; {(reached ? "reached" : "not reached")}");
        Assert.Equal(!arrives, result.GuardViolation);
    }

    /// <summary>
    /// The open list is a window of its own, outside the window around its box. The scenario may use the box, because the
    /// window around it is allowed, so it may use the list too.
    /// </summary>
    [BuildServerTheory]
    [InlineData("click")]
    [InlineData("select")]
    [InlineData("click at a point")]
    [InlineData("click in a snapshot of the list")]
    [InlineData("select in a snapshot of the list")]
    public async Task AnItemOfAnOpenList_IsAllowedWhenItsBoxIs(string way)
    {
        using var inner = new ClassicApp("pwsh.exe", "WinGuiMcp inner window");
        using var outer = new ClassicApp("powershell.exe", "WinGuiMcp outer window");
        SetParent(inner.Window, outer.Window);
        var list = inner.Open(List); // chooses "alpha"
        var box = inner.Controls[List];
        using var dispatcher = new UiaDispatcher();
        var tools = Tools(dispatcher);
        var item = await dispatcher.InvokeAsync(() =>
        {
            var ofTheList = way.EndsWith("snapshot of the list");
            var snapshot = tools.Snapshot((int)(ofTheList ? list : outer.Window), "window", "control", includeOffscreen: true);
            var node = ofTheList ? snapshot.Tree : All(snapshot.Tree).FirstOrDefault(n =>
                _session.RefTable.Resolve(n.Ref, Guid.Parse(snapshot.SnapshotId)).Element.Properties.NativeWindowHandle.ValueOrDefault == box);
            var found = node is null ? null : All(node).FirstOrDefault(n => n.Role == "ListItem" && n.Name == "beta");
            return found is null ? null : _session.RefTable.Resolve(found.Ref, Guid.Parse(snapshot.SnapshotId));
        });
        Assert.True(item is not null, "The item is not in the snapshot.");

        var args = way == "click at a point"
            ? new JsonObject { ["x"] = item.Bbox.Center.X, ["y"] = item.Bbox.Center.Y }
            : new JsonObject { ["ref"] = item.Ref };
        var result = await Step(Provider(tools, _ => false, ""), way.Split(' ')[0], args, "powershell.exe");
        SpinWait.SpinUntil(() => ClassicApp.Shown(box) == "beta", TimeSpan.FromSeconds(3));

        Assert.Equal("acted; shows beta", $"{(result.Ok ? "acted" : $"{result.ErrorCode}: {result.ErrorMessage}")}; shows {ClassicApp.Shown(box)}");
    }

    /// <summary>
    /// The first check of a step runs before any deadline, so looking up the box of an open list must not wait for its application.
    /// </summary>
    [BuildServerFact]
    public async Task TheOpenListOfAnApplicationThatHangs_IsLookedUpAtOnce()
    {
        using var app = new ClassicApp("powershell.exe");
        var list = app.Open(List);
        Assert.True(NativeMethods.GetWindowRect(list, out var area));
        var (x, y) = ((area.Left + area.Right) / 2, (area.Top + area.Bottom) / 2);
        Assert.Equal(list, NativeMethods.WindowFromPoint(new NativeMethods.POINT { X = x, Y = y }));
        Assert.NotEqual(0u, NativeMethods.GetWindowThreadProcessId(app.Window, out var pid));
        using var process = Process.GetProcessById((int)pid);
        Assert.Equal(0, NtSuspendProcess(process.Handle));
        Assert.Equal(0, SendMessageTimeoutW(app.Window, 0, 0, 0, 0, 500, out _)); // it does not answer

        var lookup = Task.Run(() => (Box: WindowOwnership.BoxOrSelf(list), At: WindowOwnership.AtPoint(x, y).Hwnd, OfBox: WindowOwnership.Describe(app.Controls[List]).ProcessName));

        Assert.True(await Task.WhenAny(lookup, Task.Delay(TimeSpan.FromSeconds(3))) == lookup, "The lookup waits for the application.");
        Assert.Equal((app.Controls[List], (int)app.Window, "powershell.exe"), await lookup);
    }

    private ToolService Tools(UiaDispatcher dispatcher)
    {
        var windows = new WindowEnumerator();
        var input = new InputSimulator();
        return new ToolService(_session, windows, _snapshots, new PatternExecutor(input, windows), input, new WindowCapture(), dispatcher);
    }

    /// <param name="process">What the scenario sees as the process of the windows that <paramref name="isOther"/> names.</param>
    private WinGuiToolStepProvider Provider(ToolService tools, Func<nint, bool> isOther, string process) => new(tools, _session, new WindowCapture())
    {
        OwnerOf = window => WindowOwnership.Describe(window) is var owner && isOther(window) ? owner with { ProcessName = process } : owner
    };

    private static Task<StepResult> Step(WinGuiToolStepProvider provider, string tool, JsonObject args, string allowed) =>
        provider.ExecuteAsync(new StepInvocation(tool, args, false, new ScenarioTarget(allowed.Split(','), null), RunDir: ""), CancellationToken.None);

    private static IEnumerable<UemNode> All(UemNode node) => (node.Children ?? []).SelectMany(All).Prepend(node);

    [DllImport("user32.dll")]
    private static extern nint SetParent(nint window, nint parent);

    [DllImport("user32.dll")]
    private static extern nint SendMessageW(nint window, int message, nint first, nint second);

    [DllImport("user32.dll")]
    private static extern nint SendMessageTimeoutW(nint window, int message, nint first, nint second, uint flags, uint milliseconds, out nint result);

    /// <summary>Stops all threads of an application that the test has started.</summary>
    [DllImport("ntdll.dll")]
    private static extern int NtSuspendProcess(nint process);

    [DllImport("user32.dll")]
    private static extern nint SetWindowLongPtrW(nint window, int index, nint value);
}
