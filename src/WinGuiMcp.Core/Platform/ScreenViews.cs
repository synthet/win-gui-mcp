using WinGuiMcp.Capture;

namespace WinGuiMcp.Platform;

/// <summary>A top-level window at one moment. The same handle with another process is another window.</summary>
/// <param name="Position"><c>GetWindowRect</c>, in physical pixels.</param>
internal readonly record struct SeenWindow(nint Handle, uint Process, ScreenRect Position)
{
    public bool Is(SeenWindow other) => Handle == other.Handle && Process == other.Process;
}

/// <summary>What one screenshot showed: the area of its image, and the windows in it, topmost first.</summary>
internal sealed record ScreenView(ScreenRect Area, IReadOnlyList<SeenWindow> Windows)
{
    /// <summary>
    /// The view of an image, or null when its windows moved, opened or closed while it was taken, because then it is not
    /// known what the image shows.
    /// </summary>
    public static ScreenView? From(ScreenRect area, IReadOnlyList<SeenWindow>? before, IReadOnlyList<SeenWindow>? after)
    {
        if (before is null || after is null)
            return null;
        var windows = before.Where(w => Overlap(w.Position, area)).ToList();
        return windows.Count > 0 && windows.SequenceEqual(after.Where(w => Overlap(w.Position, area))) ? new ScreenView(area, windows) : null;
    }

    private static bool Overlap(ScreenRect a, ScreenRect b) =>
        a.X < b.X + b.Width && b.X < a.X + a.Width && a.Y < b.Y + b.Height && b.Y < a.Y + a.Height;
}

/// <param name="Reason"><c>moved</c>, <c>otherWindow</c> or <c>closed</c>.</param>
/// <param name="Seen">Where the window was in the screenshot; only for <c>moved</c>, like <paramref name="Current"/>.</param>
internal sealed record OutdatedPoint(string Reason, nint Window, ScreenRect? Seen = null, ScreenRect? Current = null);

/// <summary>
/// Remembers what the last screenshots showed and tells whether a point that an agent read from one of them still belongs to
/// the same window at the same position (ADR-0004). It compares windows, not pixels.
/// </summary>
internal sealed class ScreenViews
{
    internal const int Kept = 20;

    private readonly object _gate = new();
    private readonly LinkedList<ScreenView> _newestFirst = new();

    /// <summary>Every visible window, topmost first; null when they cannot be read.</summary>
    internal Func<IReadOnlyList<SeenWindow>?> ReadWindows { get; init; } = VisibleWindows;

    /// <summary>Closed, hidden or cloaked. A window that is only minimised is not gone.</summary>
    internal Func<SeenWindow, bool> IsGone { get; init; } = HasGone;

    public void Add(ScreenView view)
    {
        lock (_gate)
        {
            UiaCall.ThrowIfAbandoned(); // nobody has seen the image of a call that timed out
            _newestFirst.AddFirst(view);
            if (_newestFirst.Count > Kept)
                _newestFirst.RemoveLast();
        }
    }

    public void Clear()
    {
        lock (_gate)
            _newestFirst.Clear();
    }

    /// <summary>Null when input at the point may be sent, also when no screenshot showed the point or the windows cannot be read.</summary>
    /// <param name="hit">The top-level window that would get the input.</param>
    /// <param name="wanted">The window that the caller named with <c>handle</c>. The hit window is this one or its popup.</param>
    public OutdatedPoint? Check(int x, int y, nint hit, nint? wanted)
    {
        List<ScreenView> views;
        lock (_gate)
            views = _newestFirst.Where(v => Contains(v.Area, x, y)).ToList();
        if (views.Count == 0 || ReadWindows() is not { } now)
            return null;

        var hitIndex = IndexOf(now, hit);
        var wantedIndex = wanted is null ? hitIndex : IndexOf(now, wanted.Value);
        if (hitIndex < 0 || wantedIndex < 0)
            return null; // Windows does not list the Start menu, Search and notifications

        foreach (var view in views)
        {
            var goOn = false;
            foreach (var seen in view.Windows.Where(w => Contains(w.Position, x, y)))
            {
                if ((seen.Is(now[hitIndex]) && seen.Position == now[hitIndex].Position) ||
                    (seen.Is(now[wantedIndex]) && seen.Position == now[wantedIndex].Position))
                    return null;
                if (seen.Is(now[wantedIndex]))
                    return new OutdatedPoint("moved", seen.Handle, seen.Position, now[wantedIndex].Position);
                if (IsGone(seen))
                {
                    goOn = true;
                    break;
                }
                if (!now.Take(hitIndex).Any(w => w.Is(seen) && Contains(w.Position, x, y)))
                    break;
                // It is above the hit window at this point, so it lets the click through, and the image showed what is below.
            }
            if (!goOn && wanted is null)
                return new OutdatedPoint("otherWindow", hit);
        }
        return wanted is null ? new OutdatedPoint("closed", hit) : null;
    }

    private static int IndexOf(IReadOnlyList<SeenWindow> windows, nint handle)
    {
        for (var i = 0; i < windows.Count; i++)
            if (windows[i].Handle == handle)
                return i;
        return -1;
    }

    private static bool Contains(ScreenRect area, int x, int y) =>
        x >= area.X && x < area.X + area.Width && y >= area.Y && y < area.Y + area.Height;

    /// <summary>
    /// Without windows that never get a click, such as the cursor overlay of the server: they come and go without any effect
    /// on where a click lands.
    /// </summary>
    internal static IReadOnlyList<SeenWindow>? VisibleWindows()
    {
        var windows = new List<SeenWindow>();
        return NativeMethods.EnumWindows((hwnd, _) =>
        {
            if (Read(hwnd) is { } window && !IsClickThrough(hwnd))
                windows.Add(window);
            return true;
        }, IntPtr.Zero) ? windows : null;
    }

    /// <summary>Null for a window that a user cannot see now.</summary>
    internal static SeenWindow? Read(nint hwnd)
    {
        if (!RelatedWindows.IsOnScreen(hwnd, out var rect))
            return null;
        NativeMethods.GetWindowThreadProcessId(hwnd, out var process);
        return new SeenWindow(hwnd, process, new ScreenRect(rect.Left, rect.Top, rect.Width, rect.Height));
    }

    private static bool IsClickThrough(nint hwnd)
    {
        const int both = NativeMethods.WS_EX_LAYERED | NativeMethods.WS_EX_TRANSPARENT;
        return (NativeMethods.GetWindowLongW(hwnd, NativeMethods.GWL_EXSTYLE) & both) == both;
    }

    private static bool HasGone(SeenWindow window)
    {
        if (!NativeMethods.IsWindow(window.Handle) || !NativeMethods.IsWindowVisible(window.Handle) || WindowEnumerator.IsCloaked(window.Handle))
            return true;
        NativeMethods.GetWindowThreadProcessId(window.Handle, out var process);
        return process != window.Process;
    }
}
