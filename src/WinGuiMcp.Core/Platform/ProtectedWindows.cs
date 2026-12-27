using System.Diagnostics;
using System.Runtime.InteropServices;
using WinGuiMcp.Common;

namespace WinGuiMcp.Platform;

/// <summary>
/// The server's protected windows (ADR-0002 M6, docs/tools.md "Protected windows and allowSelf"): the visible
/// top-level windows of its ancestor processes that exist at startup, plus the entries of
/// <c>WINGUI_PROTECTED_WINDOWS</c> (decimal HWNDs, or process names matched when a tool is called). Actuating
/// tools refuse such a target with <c>TargetNotAllowed</c> unless the call passes <c>allowSelf: true</c>.
/// </summary>
public sealed class ProtectedWindows
{
    public const string EnvironmentVariable = "WINGUI_PROTECTED_WINDOWS";
    public const string ReasonHostWindow = "host-window";
    public const string ReasonConfigured = "configured";
    private const int MaxAncestors = 32;

    public sealed record ProcInfo(int ParentPid, string Name, int SessionId, DateTime StartTimeUtc);

    private readonly IReadOnlyDictionary<nint, string> _windows;
    private readonly HashSet<string> _processNames;
    private readonly Func<nint, nint> _root;
    private readonly Func<nint, string> _processName;

    /// <summary>Protects nothing (tests and hosts that opt out).</summary>
    public static ProtectedWindows None { get; } = new(new Dictionary<nint, string>(), [], h => h, _ => string.Empty);

    internal ProtectedWindows(IReadOnlyDictionary<nint, string> windows, IEnumerable<string> processNames,
        Func<nint, nint> root, Func<nint, string> processName)
    {
        _windows = windows;
        _processNames = new HashSet<string>(processNames, StringComparer.OrdinalIgnoreCase);
        _root = root;
        _processName = processName;
    }

    /// <summary>Records the protected set now, at server start: later windows of those processes are not protected.</summary>
    public static ProtectedWindows Detect(string? configured)
    {
        var windows = new Dictionary<nint, string>();
        using var self = Process.GetCurrentProcess();
        var ancestors = AncestorChain(self.Id, ReadProcInfo, self.SessionId).ToHashSet();
        if (ancestors.Count > 0)
        {
            NativeMethods.EnumWindows((hWnd, _) =>
            {
                if (NativeMethods.IsWindowVisible(hWnd))
                {
                    NativeMethods.GetWindowThreadProcessId(hWnd, out var pid);
                    if (ancestors.Contains((int)pid))
                        windows[hWnd] = ReasonHostWindow;
                }
                return true;
            }, IntPtr.Zero);
        }

        var hostFound = windows.Count > 0;
        var (handles, names) = ParseConfigured(configured);
        var (matched, unmatched) = MatchEntries(handles, names, NativeMethods.IsWindow, names.Count > 0 ? OpenProcessNames() : new HashSet<string>());
        foreach (var handle in handles)
            windows.TryAdd(handle, ReasonConfigured);

        return new ProtectedWindows(windows, names, Root, ProcessNameOf)
        {
            StartupWarning = DescribeGap(hostFound, matched, unmatched),
            ProtectsNothing = !hostFound && matched.Count == 0
        };
    }

    /// <summary>Process names that have a visible window now, also one inside a window of another application.</summary>
    internal static HashSet<string> OpenProcessNames()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<uint>();
        NativeMethods.EnumWindows((hWnd, _) =>
        {
            if (NativeMethods.IsWindowVisible(hWnd))
            {
                Add(hWnd);
                NativeMethods.EnumChildWindows(hWnd, (child, _) => { Add(child); return true; }, IntPtr.Zero);
            }
            return true;
        }, IntPtr.Zero);
        return names;

        void Add(nint window)
        {
            NativeMethods.GetWindowThreadProcessId(window, out var process);
            // By the process and not by the window, which can close meanwhile while the process has another one.
            if (process != 0 && NativeMethods.IsWindowVisible(window) && seen.Add(process) && ProcessName(process) is { Length: > 0 } name)
                names.Add(name);
        }
    }

    /// <summary>
    /// Ancestor PIDs of <paramref name="pid"/>, nearest first. Stops at <c>explorer.exe</c>, a process in another
    /// session, a missing parent, or a "parent" that started after its child (its PID was reused).
    /// </summary>
    internal static IReadOnlyList<int> AncestorChain(int pid, Func<int, ProcInfo?> info, int mySession)
    {
        var chain = new List<int>();
        var child = info(pid);
        while (child is not null && chain.Count < MaxAncestors)
        {
            var parentPid = child.ParentPid;
            var parent = parentPid > 0 && parentPid != pid && !chain.Contains(parentPid) ? info(parentPid) : null;
            if (parent is null
                || parent.Name.Equals("explorer", StringComparison.OrdinalIgnoreCase)
                || parent.Name.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase)
                || parent.SessionId != mySession
                || parent.StartTimeUtc > child.StartTimeUtc)
                break;

            chain.Add(parentPid);
            child = parent;
        }
        return chain;
    }

    /// <summary>Splits <c>WINGUI_PROTECTED_WINDOWS</c>: decimal entries are HWNDs, the rest process names (".exe" optional).</summary>
    internal static (IReadOnlyList<nint> Handles, IReadOnlyList<string> Names) ParseConfigured(string? value)
    {
        var handles = new List<nint>();
        var names = new List<string>();
        foreach (var raw in (value ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (long.TryParse(raw, out var hwnd) && hwnd > 0)
                handles.Add((nint)hwnd);
            else
                names.Add((raw.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? raw[..^4] : raw).ToLowerInvariant());
        }
        return (handles, names);
    }

    internal Func<nint, nint> Parent { get; init; } = hwnd => NativeMethods.GetAncestor(hwnd, NativeMethods.GA_PARENT);

    /// <summary>Whether any window can be protected.</summary>
    public bool Any => _windows.Count > 0 || _processNames.Count > 0;

    /// <summary>The protected window that <paramref name="hwnd"/> belongs to, and why; null when not protected.</summary>
    public (nint Handle, string Reason)? Find(nint hwnd)
    {
        if (hwnd == 0)
            return null;
        var root = _root(hwnd);
        if (root == 0)
            root = hwnd;
        if (_windows.TryGetValue(root, out var reason))
            return (root, reason);
        if (IsOfProtectedProcess(root))
            return (root, ReasonConfigured);
        // A child window can be listed by itself, or be of another process than the window around it. The windows in it are
        // then protected too.
        for (var window = hwnd; window != 0 && window != root; window = Parent(window))
        {
            if (_windows.TryGetValue(window, out reason))
                return (window, reason);
            if (IsOfProtectedProcess(window))
                return (window, ReasonConfigured);
        }
        return null;
    }

    private bool IsOfProtectedProcess(nint window) => _processNames.Count > 0 && _processNames.Contains(_processName(window));

    /// <summary>
    /// What to report at startup when no host window was found; null when one was. The terminal's window can belong to a
    /// process that is not an ancestor of the server, such as the client of a terminal multiplexer (wgui-hvud3).
    /// </summary>
    public string? StartupWarning { get; private init; }

    /// <summary>At startup there was no host window, and no open window matched a configured entry.</summary>
    public bool ProtectsNothing { get; private init; }

    /// <summary>Sorts the configured entries by whether a window that is open now matches them.</summary>
    internal static (IReadOnlyList<string> Matched, IReadOnlyList<string> Unmatched) MatchEntries(
        IReadOnlyList<nint> handles, IReadOnlyList<string> names, Func<nint, bool> windowExists, IReadOnlySet<string> openProcesses)
    {
        var entries = handles.Select(h => (Text: ((long)h).ToString(), Open: windowExists(h)))
            .Concat(names.Select(n => (Text: n, Open: openProcesses.Contains(n)))).ToList();
        return (entries.Where(e => e.Open).Select(e => e.Text).ToList(), entries.Where(e => !e.Open).Select(e => e.Text).ToList());
    }

    internal static string? DescribeGap(bool hostFound, IReadOnlyList<string> matched, IReadOnlyList<string> unmatched)
    {
        if (hostFound)
            return null;

        var missing = unmatched.Count == 0 ? "" : $" No open window matches these {EnvironmentVariable} entries: {string.Join(", ", unmatched)}.";
        return matched.Count > 0
            ? $"The server found no window of the terminal or IDE that runs it. It protects only the windows that match {EnvironmentVariable} ({string.Join(", ", matched)}); check that they include that terminal or IDE.{missing}"
            : $"The server found no window of the terminal or IDE that runs it, and no window is protected, so input to that terminal or IDE is not refused.{missing} To protect it, set the environment variable {EnvironmentVariable} to its process name and restart the server.";
    }

    public bool IsProtected(nint hwnd) => Find(hwnd) is not null;

    /// <summary>Throws <c>TargetNotAllowed</c> when <paramref name="hwnd"/> is protected and <paramref name="allowSelf"/> is false.</summary>
    public void Check(nint hwnd, bool allowSelf, string tool)
    {
        if (allowSelf || Find(hwnd) is not { } hit)
            return;

        throw new ToolException(ErrorCodes.TargetNotAllowed,
            $"{tool}: the target window is protected ({hit.Reason}); it belongs to the process that runs this server or is listed in {EnvironmentVariable}. Pick the intended window, or pass allowSelf: true if this window really is the target.",
            new Dictionary<string, object?> { ["protectedHandle"] = (int)hit.Handle, ["reason"] = hit.Reason });
    }

    private static nint Root(nint hwnd) => NativeMethods.GetAncestor(hwnd, NativeMethods.GA_ROOT);

    internal static string ProcessNameOf(nint hwnd)
    {
        NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
        return ProcessName(pid);
    }

    private static string ProcessName(uint pid)
    {
        if (pid == 0)
            return string.Empty; // the window is closed; process 0 is not its process, and it has a name of its own
        try
        {
            using var p = Process.GetProcessById((int)pid);
            return p.ProcessName.ToLowerInvariant();
        }
        catch
        {
            return string.Empty;
        }
    }

    private static ProcInfo? ReadProcInfo(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            var handle = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
            if (handle == IntPtr.Zero)
                return null;
            try
            {
                var status = NativeMethods.NtQueryInformationProcess(handle, 0, out var pbi,
                    Marshal.SizeOf<NativeMethods.PROCESS_BASIC_INFORMATION>(), out _);
                if (status != 0)
                    return null;
                return new ProcInfo((int)pbi.InheritedFromUniqueProcessId, p.ProcessName, p.SessionId, p.StartTime.ToUniversalTime());
            }
            finally
            {
                NativeMethods.CloseHandle(handle);
            }
        }
        catch
        {
            return null;
        }
    }
}
