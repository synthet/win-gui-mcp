using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Windows.Threading;
using WinGuiMcp.Action;
using WinGuiMcp.Capture;
using WinGuiMcp.Perception;
using WinGuiMcp.Platform;
using WinGuiMcp.Scenarios;
using WinGuiMcp.Session;
using WinGuiMcp.Tools;

namespace WinGuiMcp.Tests;

/// <summary>
/// wgui-yc3xq: a target with only a <c>titlePattern</c> says nothing about a window without a title. Such a window is refused,
/// unless it is a menu or the like of a window that matches. The windows are real, small and never take the focus, so this
/// runs on the build server only. SendInput is replaced: nothing is clicked.
/// </summary>
[Collection("CursorOverlayWindow")]
public sealed class ScenarioUntitledWindowTests : IDisposable
{
    private const string Title = "WinGuiMcp invoice 5";
    private const uint TitleBar = 0x00C00000, Popup = 0x80000000, Child = 0x40000000, Visible = 0x10000000, NoActivate = 0x08000000;

    private readonly List<nint> _windows = [];
    private readonly Thread _thread;
    private readonly Dispatcher _owner;
    private int _sent;

    /// <summary>
    /// The windows need a thread that handles their messages until they are closed. A test goes on in another thread after an
    /// await, and there it could not close them: every message to all windows of the desktop would then wait for ever.
    /// </summary>
    public ScenarioUntitledWindowTests()
    {
        using var ready = new ManualResetEventSlim();
        Dispatcher? owner = null;
        _thread = new Thread(() =>
        {
            owner = Dispatcher.CurrentDispatcher;
            ready.Set();
            Dispatcher.Run();
        }) { IsBackground = true };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        ready.Wait();
        _owner = owner!;
    }

    public void Dispose()
    {
        _owner.Invoke(() => _windows.AsEnumerable().Reverse().ToList().ForEach(w => DestroyWindow(w)));
        _owner.InvokeShutdown();
        Assert.True(_thread.Join(TimeSpan.FromSeconds(5)));
        Assert.DoesNotContain(_windows, NativeMethods.IsWindow);
    }

    private nint Window(string title, uint style, nint owner = 0)
    {
        var window = _owner.Invoke(() => CreateWindowExW(NoActivate, "STATIC", title, style | Visible, 40, 40, 120, 60, owner, 0, 0, 0));
        Assert.NotEqual(0, window);
        _windows.Add(window);
        return window;
    }

    /// <summary>A click at a point where <paramref name="hit"/> is at the input.</summary>
    /// <param name="before">What is there at the check before the step, when it is another window.</param>
    private async Task<StepResult> ClickOn(nint hit, string titlePattern, string? process = null, nint before = 0)
    {
        var top = NativeMethods.GetAncestor(hit, NativeMethods.GA_ROOT);
        WindowOwner OwnerOf(nint window) => WindowOwnership.Describe(window) is var owner && window == top && process is not null ? owner with { ProcessName = process } : owner;
        var windows = new WindowEnumerator();
        var session = new SnapshotSession(new SystemClock());
        var input = new InputSimulator(events => { _sent++; return (uint)events.Length; }) { Foreground = () => top, WindowUnder = (_, _) => hit };
        using var dispatcher = new UiaDispatcher();
        var tools = new ToolService(session, windows, new UiaSnapshotBuilder(), new PatternExecutor(input, windows), input, new WindowCapture(), dispatcher)
        {
            Foreground = () => top,
            WindowUnder = (_, _) => hit,
            Effects = new ActionEffects
            {
                Look = () => new DesktopView([top], top),
                Describe = all => all.Distinct().ToDictionary(w => w, w => new EffectWindow((int)w, "", "app")),
                CheckDesktop = () => { }
            }
        };
        var provider = new WinGuiToolStepProvider(tools, session, new WindowCapture()) { OwnerOf = OwnerOf, OwnerAtPoint = (_, _) => OwnerOf(before == 0 ? top : before) };
        return await provider.ExecuteAsync(new StepInvocation("click", new JsonObject { ["x"] = 50, ["y"] = 50 }, false, new ScenarioTarget([], titlePattern), RunDir: ""), CancellationToken.None);
    }

    [BuildServerTheory]
    [InlineData("the window", true)]
    [InlineData("a menu that the window owns", true)]
    [InlineData("a control in a menu that the window owns", true)]
    [InlineData("a menu without an owner", true)]
    [InlineData("a submenu of a menu that the window owns", true)]
    [InlineData("a submenu of a menu without an owner", true)]
    [InlineData("a menu of another window of the application", false)]
    [InlineData("a menu of the window that owns the matching one", false)]
    [InlineData("a menu of another window without a title bar", false)]
    [InlineData("a menu of an untitled dialog that the window owns", false)]
    [InlineData("a dialog that the window owns", false)]
    [InlineData("another window of the application", false)]
    public async Task AWindowWithoutATitle_IsUsedOnlyWhenItBelongsToAMatchingOne(string what, bool allowed)
    {
        var bank = Window("WinGuiMcp bank", what.EndsWith("without a title bar") ? Popup : TitleBar);
        var main = Window(Title, TitleBar, what.EndsWith("owns the matching one") ? bank : 0);
        var hit = what switch
        {
            "the window" => main,
            "a menu that the window owns" => Window("", Popup, main),
            "a control in a menu that the window owns" => Window("", Child, Window("", Popup, main)),
            "a menu without an owner" => Window("", Popup),
            "a submenu of a menu that the window owns" => Window("", Popup, Window("", Popup, main)),
            "a submenu of a menu without an owner" => Window("", Popup, Window("", Popup)),
            "a menu of another window of the application" or "a menu of the window that owns the matching one"
                or "a menu of another window without a title bar" => Window("", Popup, bank),
            "a menu of an untitled dialog that the window owns" => Window("", Popup, Window("", TitleBar, main)),
            "a dialog that the window owns" => Window("", TitleBar, main),
            "another window of the application" => Window("", TitleBar),
            _ => throw new ArgumentOutOfRangeException(nameof(what))
        };

        var result = await ClickOn(hit, "^WinGuiMcp invoice");

        Assert.True(result.Ok == allowed, $"{result.ErrorCode}: {result.ErrorMessage}");
        Assert.Equal(allowed, _sent > 0);
        Assert.Equal(!allowed, result.GuardViolation);
        if (!allowed)
        {
            Assert.Equal(ScenarioErrorCodes.TargetNotAllowed, result.ErrorCode);
            Assert.Contains("processes", result.ErrorMessage); // what to do
        }
    }

    /// <summary>The check before the step has seen the matching window. The one at the input must refuse by itself.</summary>
    [BuildServerFact]
    public async Task AWindowWithoutATitleThatComesUpAfterTheFirstCheck_GetsNoInput()
    {
        var main = Window(Title, TitleBar);

        var result = await ClickOn(Window("", TitleBar), "^WinGuiMcp invoice", before: main);

        Assert.Equal($"{ScenarioErrorCodes.TargetNotAllowed}, 0 sent", $"{result.ErrorCode}, {_sent} sent");
        Assert.True(result.GuardViolation);
    }

    /// <summary>These patterns match an empty text too, but there is no title that they could be about.</summary>
    [BuildServerTheory]
    [InlineData("^(?!.*Bank)")]
    [InlineData(".*")]
    public async Task APatternThatMatchesNoText_DoesNotAllowAWindowWithoutATitle(string pattern)
    {
        var result = await ClickOn(Window("", TitleBar), pattern);

        Assert.Equal($"{ScenarioErrorCodes.TargetNotAllowed}, 0 sent", $"{result.ErrorCode}, {_sent} sent");
    }

    /// <summary>The matching window is of another process.</summary>
    [BuildServerFact]
    public async Task AMenuOfAnotherApplication_IsRefused()
    {
        using var app = new OtherProcess(1);
        Assert.Equal("WinGuiMcp modal test 1", WindowEnumerator.GetWindowTitle(app.Handles[0]));

        var result = await ClickOn(Window("", Popup), "^WinGuiMcp modal test");

        Assert.Equal($"{ScenarioErrorCodes.TargetNotAllowed}, 0 sent", $"{result.ErrorCode}, {_sent} sent");
    }

    /// <summary>The scenario only sees the menu as one of a restricted application. None is ever opened.</summary>
    [BuildServerFact]
    public async Task AMenuOfARestrictedApplication_IsRefusedAlthoughAMatchingWindowOwnsIt()
    {
        var result = await ClickOn(Window("", Popup, Window(Title, TitleBar)), "^WinGuiMcp invoice", process: "regedit.exe");

        Assert.Equal($"{ScenarioErrorCodes.TargetNotAllowed}, 0 sent", $"{result.ErrorCode}, {_sent} sent");
        Assert.Contains("restricted", result.ErrorMessage);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowExW(uint exStyle, string className, string title, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(nint hwnd);
}
