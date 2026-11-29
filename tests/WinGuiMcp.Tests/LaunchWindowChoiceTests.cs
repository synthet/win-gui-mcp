using WinGuiMcp.Perception;
using WinGuiMcp.Platform;
using Xunit;

namespace WinGuiMcp.Tests;

// wgui-tjexv (ADR-0002 B5): launch_app returns a window created by the launch, falls back to an existing window of
// the expected process only after the wait, and never returns a protected window.
public sealed class LaunchWindowChoiceTests
{
    private static WindowInfo W(int handle, string process, string title = "Untitled - Notepad", bool foreground = false, int pid = 100) =>
        new() { Handle = handle, Title = title, ProcessName = process, Pid = pid, IsForeground = foreground, IsMinimized = false };

    private static readonly Func<nint, bool> NoneProtected = _ => false;

    // The old choice preferred the foreground, highest-handle window of the process, which is the existing one here.
    private static readonly WindowInfo Existing = W(900, "Notepad", foreground: true, pid: 100);
    private static readonly WindowInfo Fresh = W(500, "Notepad", pid: 200);

    [Fact]
    public void New_window_wins_over_an_existing_window_of_the_same_process()
    {
        var r = WindowEnumerator.ChooseLaunchWindow([Existing, Fresh], new HashSet<int> { 900 }, NoneProtected,
            allowExisting: false, "notepad.exe", null, launcherPid: -1, processNameHint: "");
        Assert.NotNull(r);
        Assert.Equal(500, r.Handle);
        Assert.True(r.IsNew);
    }

    [Fact]
    public void While_waiting_an_existing_window_is_not_returned()
    {
        var r = WindowEnumerator.ChooseLaunchWindow([Existing], new HashSet<int> { 900 }, NoneProtected,
            allowExisting: false, "notepad.exe", null, -1, "");
        Assert.Null(r);
    }

    [Fact]
    public void After_the_wait_an_existing_window_of_the_process_is_returned_with_isNew_false()
    {
        var r = WindowEnumerator.ChooseLaunchWindow([Existing], new HashSet<int> { 900 }, NoneProtected,
            allowExisting: true, "notepad.exe", null, -1, "");
        Assert.NotNull(r);
        Assert.Equal(900, r.Handle);
        Assert.False(r.IsNew);
    }

    [Fact]
    public void Fallback_never_returns_a_protected_window()
    {
        var r = WindowEnumerator.ChooseLaunchWindow([Existing], new HashSet<int> { 900 }, h => h == 900,
            allowExisting: true, "notepad.exe", null, -1, "");
        Assert.Null(r);
    }

    [Fact]
    public void A_new_protected_window_is_skipped()
    {
        var r = WindowEnumerator.ChooseLaunchWindow([Fresh], new HashSet<int>(), h => h == 500,
            allowExisting: false, "notepad.exe", null, -1, "");
        Assert.Null(r);
    }

    [Fact]
    public void Fallback_ignores_a_window_of_another_process_that_only_matches_by_title()
    {
        var browser = W(700, "msedge", title: "notepad tips - Browser", pid: 300);
        var r = WindowEnumerator.ChooseLaunchWindow([browser], new HashSet<int> { 700 }, NoneProtected,
            allowExisting: true, "notepad.exe", null, -1, "");
        Assert.Null(r);
    }

    [Fact]
    public void Launcher_pid_window_is_new()
    {
        var r = WindowEnumerator.ChooseLaunchWindow([Existing, Fresh], new HashSet<int> { 900 }, NoneProtected,
            allowExisting: false, "notepad.exe", null, launcherPid: 200, processNameHint: "");
        Assert.Equal(500, r!.Handle);
        Assert.True(r.IsNew);
    }
}
