using System.Text.Json.Serialization;
using WinGuiMcp.Capture;

namespace WinGuiMcp.Platform;

/// <param name="Owner">The owner window's handle; null, also written as null, when the window has none.</param>
public sealed record RelatedWindow(int Handle, string Title, string ClassName,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] int? Owner, ScreenRect Rect);

/// <summary>
/// Finds windows that may explain why a window does not respond as expected. Reads window state from the OS only, so it
/// also answers for an application that hangs.
/// </summary>
public static class RelatedWindows
{
    private const string AppFrameClass = "ApplicationFrameWindow";

    /// <summary>The desktop and the taskbar, which belong to the same process as Explorer's folder windows.</summary>
    private static readonly string[] ShellClasses = ["Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd"];

    /// <summary>The other top-level windows of the same application that a user can see, topmost first.</summary>
    public static IReadOnlyList<RelatedWindow> OfSameApp(nint handle)
    {
        var root = NativeMethods.GetAncestor(handle, NativeMethods.GA_ROOT);
        if (root == 0)
            root = handle;
        var results = new List<RelatedWindow>();
        if (AppProcess(root) is not { } app)
            return results;

        NativeMethods.EnumWindows((hwnd, _) =>
        {
            if (hwnd == root || !IsOnScreen(hwnd, out var rect) || AppProcess(hwnd) != app)
                return true;
            var className = WindowEnumerator.GetWindowClassName(hwnd);
            if (ShellClasses.Contains(className))
                return true;

            var owner = NativeMethods.GetWindow(hwnd, NativeMethods.GW_OWNER);
            results.Add(new RelatedWindow((int)hwnd, WindowEnumerator.GetWindowTitle(hwnd), className, owner == 0 ? null : (int)owner,
                new ScreenRect(rect.Left, rect.Top, rect.Width, rect.Height)));
            return true;
        }, IntPtr.Zero);
        return results;
    }

    private static bool IsOnScreen(nint hwnd, out NativeMethods.RECT rect)
    {
        rect = default;
        return NativeMethods.IsWindowVisible(hwnd) && !NativeMethods.IsIconic(hwnd) && !WindowEnumerator.IsCloaked(hwnd) &&
               NativeMethods.GetWindowRect(hwnd, out rect) && rect.Width > 0 && rect.Height > 0;
    }

    /// <summary>
    /// The process of the application a window shows. One host process owns the frames of all Store apps, so for a frame
    /// it is the process of the app inside it; null when that is not known.
    /// </summary>
    private static uint? AppProcess(nint hwnd)
    {
        NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0)
            return null;
        if (WindowEnumerator.GetWindowClassName(hwnd) != AppFrameClass)
            return pid;

        uint? hosted = null;
        NativeMethods.EnumChildWindows(hwnd, (child, _) =>
        {
            NativeMethods.GetWindowThreadProcessId(child, out var childPid);
            if (childPid != 0 && childPid != pid)
                hosted = childPid;
            return hosted is null;
        }, IntPtr.Zero);
        return hosted;
    }
}
