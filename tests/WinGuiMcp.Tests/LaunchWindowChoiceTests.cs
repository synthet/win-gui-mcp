using WinGuiMcp.Perception;
using WinGuiMcp.Platform;
using Xunit;

namespace WinGuiMcp.Tests;

// wgui-tjexv (ADR-0002 B5): launch_app returns a window created by the launch, falls back to an existing window of
// the expected process only after the wait, and never returns a protected window.
public sealed class LaunchWindowChoiceTests
{
    private static WindowInfo W(int handle, string process, string title = "Untitled - Notepad", bool foreground = false, int pid = 100, bool minimized = false) =>
        new()
        {
            Handle = handle, Title = title, ProcessName = process, Pid = pid, IsForeground = foreground, IsMinimized = minimized,
            Rect = new(0, 0, 800, 600), Monitor = "DISPLAY1", Dpi = 96, IsCloaked = false
        };

    private static readonly Func<nint, bool> NoneProtected = _ => false;
    private static readonly Func<WindowInfo, WindowEnumerator.WindowTraits> Normal = _ => Traits();

    private static WindowEnumerator.WindowTraits Traits(long area = 800 * 600, bool cloaked = false, bool tool = false, bool title = true) =>
        new(area, cloaked, tool, title);

    // The old choice preferred the foreground, highest-handle window of the process, which is the existing one here.
    private static readonly WindowInfo Existing = W(900, "Notepad", foreground: true, pid: 100);
    private static readonly WindowInfo Fresh = W(500, "Notepad", pid: 200);

    [Fact]
    public void New_window_wins_over_an_existing_window_of_the_same_process()
    {
        var r = WindowEnumerator.ChooseLaunchWindow([Existing, Fresh], new HashSet<int> { 900 }, NoneProtected,
            Normal, allowExisting: false, "notepad.exe", null, launcherPid: -1, processNameHint: "");
        Assert.NotNull(r);
        Assert.Equal(500, r.Handle);
        Assert.True(r.IsNew);
    }

    [Fact]
    public void While_waiting_an_existing_window_is_not_returned()
    {
        var r = WindowEnumerator.ChooseLaunchWindow([Existing], new HashSet<int> { 900 }, NoneProtected,
            Normal, allowExisting: false, "notepad.exe", null, -1, "");
        Assert.Null(r);
    }

    [Fact]
    public void After_the_wait_an_existing_window_of_the_process_is_returned_with_isNew_false()
    {
        var r = WindowEnumerator.ChooseLaunchWindow([Existing], new HashSet<int> { 900 }, NoneProtected,
            Normal, allowExisting: true, "notepad.exe", null, -1, "");
        Assert.NotNull(r);
        Assert.Equal(900, r.Handle);
        Assert.False(r.IsNew);
    }

    [Fact]
    public void Fallback_never_returns_a_protected_window()
    {
        var r = WindowEnumerator.ChooseLaunchWindow([Existing], new HashSet<int> { 900 }, h => h == 900,
            Normal, allowExisting: true, "notepad.exe", null, -1, "");
        Assert.Null(r);
    }

    [Fact]
    public void A_new_protected_window_is_skipped()
    {
        var r = WindowEnumerator.ChooseLaunchWindow([Fresh], new HashSet<int>(), h => h == 500,
            Normal, allowExisting: false, "notepad.exe", null, -1, "");
        Assert.Null(r);
    }

    [Fact]
    public void Fallback_ignores_a_window_of_another_process_that_only_matches_by_title()
    {
        var browser = W(700, "msedge", title: "notepad tips - Browser", pid: 300);
        var r = WindowEnumerator.ChooseLaunchWindow([browser], new HashSet<int> { 700 }, NoneProtected,
            Normal, allowExisting: true, "notepad.exe", null, -1, "");
        Assert.Null(r);
    }

    [Fact]
    public void After_the_wait_a_new_window_still_wins_over_a_better_ranked_existing_one()
    {
        // The new window can appear after the last poll, and with waitForWindowMs 0 there is no poll at all.
        var r = WindowEnumerator.ChooseLaunchWindow([Existing, Fresh], new HashSet<int> { 900 }, NoneProtected,
            Normal, allowExisting: true, "notepad.exe", null, -1, "");
        Assert.Equal(500, r!.Handle);
        Assert.True(r.IsNew);
    }

    [Theory]
    [InlineData("calc.exe", "calc")]
    [InlineData("ms-settings:", "explorer")]    // LaunchApp opens Settings through explorer.exe
    public void Fallback_ignores_a_frame_host_window_of_another_app(string path, string hint)
    {
        var photos = W(900, "ApplicationFrameHost", title: "Photos", foreground: true);
        var r = WindowEnumerator.ChooseLaunchWindow([photos], new HashSet<int> { 900 }, NoneProtected,
            Normal, allowExisting: true, path, null, -1, hint);
        Assert.Null(r);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Settings_never_resolves_to_an_explorer_window(bool existing)
    {
        var folder = W(900, "explorer", title: "Documents", foreground: true, pid: 100);
        var settings = W(901, "ApplicationFrameHost", title: "Window", pid: 300);
        var before = existing ? new HashSet<int> { 900, 901 } : [];
        WindowEnumerator.WindowTraits Describe(WindowInfo w) => Traits() with { HostedProcess = w.Handle == 901 ? "SystemSettings" : null };

        Assert.Null(WindowEnumerator.ChooseLaunchWindow([folder], before, NoneProtected,
            Describe, allowExisting: true, "ms-settings:display", null, -1, "explorer"));
        var r = WindowEnumerator.ChooseLaunchWindow([folder, settings], before, NoneProtected,
            Describe, allowExisting: true, "ms-settings:display", null, -1, "explorer");
        Assert.Equal(901, r!.Handle);
        Assert.Equal(!existing, r.IsNew);
    }

    private const string CalculatorUri = @"shell:AppsFolder\Microsoft.WindowsCalculator_8wekyb3d8bbwe!App";

    [Theory]
    [InlineData("notepad.exe", null, "notepad", "notepad++", false)]
    [InlineData("notepad.exe", null, "", "notepad++", false)]
    [InlineData("notepad.exe", null, "notepad", "Notepad", true)]
    [InlineData("cmd.exe", null, "cmd", "Microsoft.CmdPal.UI", false)]
    [InlineData(CalculatorUri, null, "", "Microsoft.Photos", false)]    // the file stem would be "Microsoft"
    [InlineData(CalculatorUri, null, "explorer", "explorer", false)]    // the shell that starts the app is not the app
    [InlineData(null, "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", "explorer", "explorer", false)]
    [InlineData("calc.exe", null, "calc", "CalculatorApp", true)]
    [InlineData("calc.exe", null, "", "CalculatorApp", true)]
    [InlineData("calc.exe", null, "calc", "LibreCalc", false)]
    [InlineData("wt.exe", null, "wt", "WindowsTerminal", true)]
    [InlineData("wt.exe", null, "wt", "WindowsTerminalHelper", false)]
    public void Fallback_needs_the_exact_process(string? path, string? appUserModelId, string hint, string process, bool returned)
    {
        var r = WindowEnumerator.ChooseLaunchWindow([W(900, process, foreground: true)], new HashSet<int> { 900 }, NoneProtected,
            Normal, allowExisting: true, path, appUserModelId, -1, hint);
        Assert.Equal(returned ? 900 : null, r?.Handle);
        if (returned)
            Assert.False(r!.IsNew);
    }

    [Fact]
    public void Fallback_prefers_the_exact_process_over_a_foreground_window_with_a_similar_name()
    {
        var r = WindowEnumerator.ChooseLaunchWindow([W(901, "notepad++", foreground: true), W(900, "Notepad")], new HashSet<int> { 900, 901 },
            NoneProtected, Normal, allowExisting: true, "notepad.exe", null, -1, "notepad");
        Assert.Equal(900, r!.Handle);
        Assert.False(r.IsNew);
    }

    [Theory]
    [InlineData("CalculatorApp", true, true)]
    [InlineData("CalculatorApp", false, true)]
    [InlineData("LibreCalc", true, false)]
    [InlineData("Microsoft.Photos", true, false)]
    [InlineData("Microsoft.Photos", false, false)]
    [InlineData(null, true, false)]    // open before the launch and not identified: not enough
    [InlineData(null, false, true)]    // just opened: the app's window may not be inside yet
    public void A_frame_host_window_counts_by_the_app_it_hosts(string? hosted, bool existing, bool returned)
    {
        var frame = W(900, "ApplicationFrameHost", title: "Window");
        var before = existing ? new HashSet<int> { 900 } : [];
        var r = WindowEnumerator.ChooseLaunchWindow([frame], before, NoneProtected,
            _ => Traits() with { HostedProcess = hosted }, allowExisting: true, "calc.exe", null, -1, "calc");
        Assert.Equal(returned ? 900 : null, r?.Handle);
        if (returned)
            Assert.Equal(!existing, r!.IsNew);
    }

    [Fact]
    public void Launcher_pid_window_is_new()
    {
        var r = WindowEnumerator.ChooseLaunchWindow([Existing, Fresh], new HashSet<int> { 900 }, NoneProtected,
            Normal, allowExisting: false, "notepad.exe", null, launcherPid: 200, processNameHint: "");
        Assert.Equal(500, r!.Handle);
        Assert.True(r.IsNew);
    }

    // wgui-t1saf: helper windows, ranking and wt.exe

    private static int? Best(params (WindowInfo, WindowEnumerator.WindowTraits)[] candidates) =>
        WindowEnumerator.RankLaunchCandidates(candidates).FirstOrDefault()?.Handle;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_zero_size_window_is_never_returned(bool allowExisting)
    {
        // Seen with a GPUI app: a zero-size helper with the launcher's pid came first in z-order.
        var helper = W(1, "app", title: "app", foreground: true, pid: 200);
        var main = W(2, "app", title: "App", pid: 200);
        WindowEnumerator.WindowTraits Describe(WindowInfo w) => w.Handle == 1 ? Traits(area: 0, title: false) : Traits();

        var r = WindowEnumerator.ChooseLaunchWindow([helper, main], new HashSet<int>(), NoneProtected,
            Describe, allowExisting, "app.exe", null, launcherPid: 200, processNameHint: "app");
        Assert.Equal(2, r!.Handle);
        Assert.Null(WindowEnumerator.ChooseLaunchWindow([helper], new HashSet<int>(), NoneProtected,
            Describe, allowExisting, "app.exe", null, 200, "app"));
    }

    [Fact]
    public void Ranking_applies_each_rule_before_the_next()
    {
        var big = 4000L * 2000;
        var min = W(1, "app", title: "a", pid: 1, minimized: true);
        Assert.Equal(2, Best((W(1, "app", foreground: true), Traits(big, cloaked: true)), (W(2, "app"), Traits(tool: true, title: false))));
        Assert.Equal(2, Best((W(1, "app", foreground: true), Traits(big, tool: true)), (W(2, "app"), Traits(title: false))));
        Assert.Equal(2, Best((W(1, "app", foreground: true), Traits(big, title: false)), (W(2, "app"), Traits())));
        Assert.Equal(2, Best((min, Traits(big)), (W(2, "app"), Traits())));
        Assert.Equal(2, Best((W(1, "app"), Traits(big)), (W(2, "app", foreground: true), Traits())));
        Assert.Equal(2, Best((W(9, "app"), Traits(100)), (W(2, "app"), Traits(200))));
    }

    [Fact]
    public void A_better_ranked_existing_or_protected_window_does_not_beat_the_new_one()
    {
        var windows = new[] { W(1, "app", foreground: true), W(2, "app", foreground: true), W(3, "app") };
        var r = WindowEnumerator.ChooseLaunchWindow(windows, new HashSet<int> { 1 }, h => h == 2,
            w => w.Handle == 3 ? Traits(area: 1, cloaked: true, title: false) : Traits(), allowExisting: false, "app.exe", null, -1, "");
        Assert.Equal(3, r!.Handle);
        Assert.True(r.IsNew);
    }

    [Theory]
    [InlineData("wt.exe", "")]
    [InlineData("wt", "wt")]
    [InlineData(@"C:\Users\me\AppData\Local\Microsoft\WindowsApps\wt.exe", "wt")]
    public void Wt_finds_the_new_Windows_Terminal_window_and_not_an_unrelated_one(string path, string hint)
    {
        var unrelated = W(50, "chrome", title: "New tab", foreground: true, pid: 300);
        var terminal = W(40, "WindowsTerminal", title: "PowerShell", pid: 400);

        var r = WindowEnumerator.ChooseLaunchWindow([unrelated, terminal], new HashSet<int>(), NoneProtected,
            Normal, allowExisting: false, path, null, launcherPid: 200, processNameHint: hint);
        Assert.Equal(40, r!.Handle);
        Assert.Null(WindowEnumerator.ChooseLaunchWindow([unrelated], new HashSet<int>(), NoneProtected,
            Normal, allowExisting: false, path, null, 200, hint));
    }
}
