using FlaUI.UIA3;

namespace WinGuiMcp.Tests;

/// <summary>
/// Two threads that make the first UIA calls of a process at the same moment can get E_FAIL when attaching to a window.
/// The server starts UIA on one worker; test classes run in parallel, so those that attach to windows call this first.
/// </summary>
internal static class UiaWarmUp
{
    private static readonly Lazy<bool> Done = new(() =>
    {
        using var automation = new UIA3Automation();
        _ = automation.FromHandle(automation.GetDesktop().Properties.NativeWindowHandle.Value).Name;
        return true;
    });

    public static void Once() => _ = Done.Value;
}
