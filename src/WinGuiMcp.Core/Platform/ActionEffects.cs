using System.Diagnostics;
using WinGuiMcp.Common;
using WinGuiMcp.Overlay;

namespace WinGuiMcp.Platform;

/// <summary>One look at the desktop: the top-level windows a user can see or has minimised, topmost first.</summary>
internal readonly record struct DesktopView(IReadOnlyList<nint> Windows, nint Foreground);

public sealed record EffectWindow(int Handle, string Title, string ProcessName);

/// <param name="Windows">The windows of <paramref name="View"/> as they were then, because a closed one cannot be asked any more.</param>
internal sealed record EffectBaseline(DesktopView View, IReadOnlyDictionary<nint, EffectWindow> Windows);

/// <summary>
/// Reports which top-level windows opened or closed during an action and which window has the foreground afterwards
/// (ADR-0003). Reads window state from the OS only, so it also answers for an application that hangs. It never fails an
/// action that was carried out: when a read fails, the effect is <c>unknown</c>.
/// </summary>
internal sealed class ActionEffects
{
    internal const int PollMs = 25;
    /// <summary>The shortest watch, also after an early change: a menu closes first, then the dialog opens.</summary>
    internal const int WatchMs = 300;
    /// <summary>After that it goes on until nothing has changed for this long.</summary>
    internal const int SettleMs = 100;
    internal const int MaxWatchMs = 600;
    internal const int MaxListed = 10;

    // One thread works on one call at a time, and a call that was given up keeps its thread, so it cannot change this for the next one.
    [ThreadStatic] private static nint _broughtToFront;

    // Replaced by tests.
    internal Func<DesktopView> Look { get; init; } = LookAtDesktop;
    internal Func<IReadOnlyList<nint>, IReadOnlyDictionary<nint, EffectWindow>> Describe { get; init; } = DescribeWindows;
    internal System.Action CheckDesktop { get; init; } = InputBoundary.ThrowIfInteractiveDesktop;
    internal Func<long> NowMs { get; init; } = () => (long)Stopwatch.GetElapsedTime(0).TotalMilliseconds;
    internal Action<int> Sleep { get; init; } = Thread.Sleep;

    /// <summary>Says that the server itself brought a window to the front, so that this is not reported as an effect.</summary>
    internal static void NoteBroughtToFront(nint window) => _broughtToFront = window;

    /// <summary>The look before the action. Null when it failed; the action goes on all the same.</summary>
    public EffectBaseline? Start()
    {
        _broughtToFront = 0;
        try
        {
            var view = Look();
            return new EffectBaseline(view, Describe(view.Windows));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>Watches the desktop for a short time and returns the <c>effect</c> object.</summary>
    /// <param name="target">
    /// The window the action was for. It may come to the front: Windows activates a clicked window, and UIA sets the focus to the
    /// element before it calls a pattern (<c>IUIAutomation2::AutoSetFocus</c>, on by default).
    /// </param>
    public IReadOnlyDictionary<string, object?> Finish(EffectBaseline? before, nint target)
    {
        if (before is null)
            return Unknown("The windows could not be read before the action.");
        try
        {
            var expected = _broughtToFront != 0 ? _broughtToFront : before.View.Foreground;
            var started = NowMs();
            var now = Watch(before.View, started);
            var waited = NowMs() - started;
            CheckDesktop();

            var opened = now.Windows.Where(w => !before.Windows.ContainsKey(w)).ToList();
            var left = now.Windows.ToHashSet();
            var closed = before.View.Windows.Where(w => !left.Contains(w)).ToList();
            var described = Describe([.. opened.Take(MaxListed), .. now.Foreground == 0 ? [] : new[] { now.Foreground }]);

            var effect = new Dictionary<string, object?>
            {
                ["windows"] = opened.Count + closed.Count > 0 ? "changed" : "unchanged",
                ["opened"] = opened.Take(MaxListed).Select(w => described[w]).ToArray(),
                ["closed"] = closed.Take(MaxListed).Select(w => before.Windows[w]).ToArray()
            };
            if (opened.Count > MaxListed || closed.Count > MaxListed)
                effect["truncated"] = true;
            effect["foreground"] = now.Foreground == 0 ? null : new
            {
                handle = (int)now.Foreground,
                title = described[now.Foreground].Title,
                processName = described[now.Foreground].ProcessName,
                changed = now.Foreground != expected && now.Foreground != target
            };
            effect["waitedMs"] = waited;
            return effect;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Unknown(ex is ToolException ? ex.Message : "The windows could not be read after the action.");
        }
    }

    private DesktopView Watch(DesktopView last, long started)
    {
        long changedAt = -SettleMs;
        while (true)
        {
            UiaCall.ThrowIfAbandoned();
            var at = NowMs() - started;
            var now = Look();
            if (now.Foreground != last.Foreground || now.Windows.Count != last.Windows.Count || now.Windows.Except(last.Windows).Any())
                changedAt = at;
            if (at >= WatchMs && (at - changedAt >= SettleMs || at >= MaxWatchMs))
                return now;
            last = now;
            Sleep(PollMs);
        }
    }

    private static Dictionary<string, object?> Unknown(string reason) => new() { ["windows"] = "unknown", ["reason"] = reason };

    internal static DesktopView LookAtDesktop()
    {
        var windows = new List<nint>();
        // It fails for example without access to the desktop. An empty list would mean that every window has closed.
        if (!NativeMethods.EnumWindows((hwnd, _) =>
            {
                if (IsListed(hwnd))
                    windows.Add(hwnd);
                return true;
            }, IntPtr.Zero))
            throw new InvalidOperationException("The windows could not be listed.");
        return new DesktopView(windows, NativeMethods.GetForegroundWindow());
    }

    /// <summary>A minimised window counts, else minimising would look like closing. A minimised Store app is also cloaked.</summary>
    private static bool IsListed(nint hwnd) =>
        NativeMethods.IsWindowVisible(hwnd)
        && (NativeMethods.IsIconic(hwnd)
            || (!WindowEnumerator.IsCloaked(hwnd) && NativeMethods.GetWindowRect(hwnd, out var rect) && rect.Width > 0 && rect.Height > 0))
        && !CursorOverlay.Owns(hwnd) && !IsDecoration(WindowEnumerator.GetWindowClassName(hwnd));

    /// <summary>A classic tooltip or the shadow of a menu. WinForms puts its own text around the name of the tooltip class.</summary>
    internal static bool IsDecoration(string className) =>
        className == "SysShadow" || className.Contains("tooltips_class32", StringComparison.OrdinalIgnoreCase);

    private static IReadOnlyDictionary<nint, EffectWindow> DescribeWindows(IReadOnlyList<nint> windows)
    {
        var names = new Dictionary<uint, string>();
        var described = new Dictionary<nint, EffectWindow>();
        foreach (var hwnd in windows)
        {
            NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
            if (!names.TryGetValue(pid, out var name))
                names[pid] = name = WindowEnumerator.GetProcessName((int)pid);
            described[hwnd] = new EffectWindow((int)hwnd, WindowEnumerator.GetWindowTitle(hwnd), name);
        }
        return described;
    }
}
