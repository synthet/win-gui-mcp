using System.Text.Json.Serialization;
using WinGuiMcp.Capture;
using WinGuiMcp.Overlay;

namespace WinGuiMcp.Platform;

/// <param name="Owner">The owner window's handle; null, also written as null, when the window has none.</param>
public sealed record RelatedWindow(int Handle, string Title, string ClassName,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] int? Owner, ScreenRect Rect);

/// <param name="SameApp">Another window of the target's application.</param>
/// <param name="CoversTarget">Above the target in Z-order, and their rectangles overlap.</param>
public sealed record NearbyWindow(int Handle, string Title, string ProcessName, string ClassName, bool SameApp, bool CoversTarget);

public sealed record StuckWindow(int Handle, string Title, string ProcessName);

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

    /// <summary>
    /// The other visible windows of the target's application and the windows of any application that cover the target,
    /// topmost first.
    /// </summary>
    public static IReadOnlyList<NearbyWindow> Around(nint handle)
    {
        var root = NativeMethods.GetAncestor(handle, NativeMethods.GA_ROOT);
        if (root == 0)
            root = handle;
        var app = AppProcess(root);
        var hasRect = NativeMethods.GetWindowRect(root, out var target);
        target = WindowCapture.ExtendedFrameBounds(root) ?? target;
        var results = new List<NearbyWindow>();
        var above = true; // the enumeration runs from the top down

        NativeMethods.EnumWindows((hwnd, _) =>
        {
            if (hwnd == root)
            {
                above = false;
                return true;
            }
            if (!IsOnScreen(hwnd, out var rect))
                return true;
            var sameApp = app is not null && AppProcess(hwnd) == app;
            var covers = above && hasRect && WindowCapture.Overlaps(target, [WindowCapture.ExtendedFrameBounds(hwnd) ?? rect]);
            if (!sameApp && !covers)
                return true;
            var className = WindowEnumerator.GetWindowClassName(hwnd);
            if (ShellClasses.Contains(className))
                return true;

            NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
            results.Add(new NearbyWindow((int)hwnd, WindowEnumerator.GetWindowTitle(hwnd), WindowEnumerator.GetProcessName((int)pid),
                className, sameApp, covers));
            return true;
        }, IntPtr.Zero);
        return results;
    }

    /// <summary>
    /// Adds <c>relatedWindows</c> to an error's details when its target window is known. Never throws: it also runs on a
    /// timer thread, and the error itself matters more than its details.
    /// </summary>
    internal static Dictionary<string, object?> Explain(nint target, Dictionary<string, object?>? details = null)
    {
        details ??= [];
        try
        {
            if (target != 0)
                details["relatedWindows"] = Around(target);
        }
        catch (Exception)
        {
            // The error is reported without the list.
        }
        return details;
    }

    /// <param name="App">The process of the application, as from <see cref="AppProcess"/>.</param>
    internal readonly record struct WindowFacts(nint Owner, bool Visible, bool HasTitleBar, uint? App, string ClassName);

    private static WindowFacts Facts(nint window) => new(
        NativeMethods.GetWindow(window, NativeMethods.GW_OWNER),
        NativeMethods.IsWindowVisible(window),
        (NativeMethods.GetWindowLongW(window, NativeMethods.GWL_STYLE) & NativeMethods.WS_CAPTION) == NativeMethods.WS_CAPTION,
        AppProcess(window),
        WindowEnumerator.GetWindowClassName(window));

    /// <summary>
    /// True when a top-level window counts as part of <paramref name="target"/>, such as its menu, drop-down list or tooltip:
    /// it has no title bar, and its owners lead to the target. Many menus have no owner, or a hidden one. For them it is
    /// enough that the application is the same.
    /// </summary>
    internal static bool IsPopupOf(nint window, nint target, Func<nint, WindowFacts>? read = null)
    {
        read ??= Facts;
        var facts = read(window);
        if (facts.HasTitleBar || ShellClasses.Contains(facts.ClassName))
            return false;
        var (app, owner) = (facts.App, facts.Owner);
        for (var depth = 0; owner != 0 && depth < 16; depth++)
        {
            if (owner == target)
                return true;
            var next = read(owner);
            if (ShellClasses.Contains(next.ClassName))
                return false;
            if (!next.Visible || next.HasTitleBar && Owns(owner, target, read))
                break;
            if (next.HasTitleBar)
                return false; // it belongs to that window
            owner = next.Owner;
        }
        return app is not null && app == read(target).App;
    }

    private static bool Owns(nint owner, nint window, Func<nint, WindowFacts> read)
    {
        for (var depth = 0; window != 0 && depth < 16; depth++)
        {
            window = read(window).Owner;
            if (window == owner)
                return true;
        }
        return false;
    }

    internal static StuckWindow DescribeStuck(nint window)
    {
        NativeMethods.GetWindowThreadProcessId(window, out var pid);
        return new StuckWindow((int)window, WindowEnumerator.GetWindowTitle(window), WindowEnumerator.GetProcessName((int)pid));
    }

    internal static bool IsOnScreen(nint hwnd, out NativeMethods.RECT rect)
    {
        rect = default;
        return NativeMethods.IsWindowVisible(hwnd) && !NativeMethods.IsIconic(hwnd) && !WindowEnumerator.IsCloaked(hwnd) &&
               NativeMethods.GetWindowRect(hwnd, out rect) && rect.Width > 0 && rect.Height > 0 && !CursorOverlay.Owns(hwnd);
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
