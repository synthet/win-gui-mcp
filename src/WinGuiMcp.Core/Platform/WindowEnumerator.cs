using System.Diagnostics;
using System.Runtime.InteropServices;
using WinGuiMcp.Capture;
using WinGuiMcp.Common;
using WinGuiMcp.Overlay;
using WinGuiMcp.Perception;

namespace WinGuiMcp.Platform;

public sealed class WindowEnumerator
{
    /// <summary>By its class, because more than one number names the desktop window. Replaced by tests that use it as a window that always exists.</summary>
    internal Func<nint, bool> IsDesktop { get; init; } = handle => GetWindowClassName(handle) == "#32769";

    public void ValidateHandle(nint handle)
    {
        if (handle == 0)
            throw new ToolException(ErrorCodes.InvalidArgument, "handle must be a non-zero HWND integer.");
        if (!NativeMethods.IsWindow(handle))
            throw new ToolException(ErrorCodes.WindowGone, "Window handle is no longer valid.");
        // All windows are its children: their elements would count as elements of the desktop, also for the check for protected windows.
        if (IsDesktop(handle))
            throw new ToolException(ErrorCodes.InvalidArgument, $"handle {handle} is the desktop itself, which holds every window. Pass the handle of one window from list_windows.");
        UiaCall.SetTarget(handle);
    }

    public IReadOnlyList<WindowInfo> ListWindows(string? filter, bool includeMinimized)
    {
        var foreground = NativeMethods.GetForegroundWindow();
        var results = new List<WindowInfo>();

        NativeMethods.EnumWindows((hWnd, _) =>
        {
            if (hWnd == NativeMethods.GetShellWindow())
                return true;

            if (!NativeMethods.IsWindowVisible(hWnd) || CursorOverlay.Owns(hWnd))
                return true;

            var minimized = NativeMethods.IsIconic(hWnd);
            if (minimized && !includeMinimized)
                return true;

            var title = GetWindowTitle(hWnd);
            NativeMethods.GetWindowThreadProcessId(hWnd, out var pid);
            var processName = GetProcessName((int)pid);

            if (string.IsNullOrWhiteSpace(title))
            {
                if (string.IsNullOrWhiteSpace(processName))
                    return true;
                title = processName;
            }

            if (!MatchesFilter(filter, title, processName))
                return true;

            // Both fail only when the window was destroyed during the enumeration.
            var dpi = (int)NativeMethods.GetDpiForWindow(hWnd);
            if (dpi == 0 || !NativeMethods.GetWindowRect(hWnd, out var rect))
                return true;

            results.Add(new WindowInfo
            {
                Handle = (int)hWnd,
                Title = title,
                ProcessName = processName,
                Pid = (int)pid,
                IsForeground = hWnd == foreground,
                IsMinimized = minimized,
                Rect = new ScreenRect(rect.Left, rect.Top, rect.Width, rect.Height),
                Monitor = MonitorDeviceName(hWnd),
                Dpi = dpi,
                IsCloaked = IsCloaked(hWnd)
            });

            return true;
        }, IntPtr.Zero);

        return results;
    }

    /// <summary>Milliseconds to wait before the second foreground check after a window switch (ADR-0002 B1).</summary>
    internal const int SettleRecheckMs = 100;

    /// <summary>
    /// Brings the window to the foreground and verifies it is still there; returns the foreground HWND.
    /// After a switch it checks again <see cref="SettleRecheckMs"/> later, so focus stolen right after the
    /// switch fails with <c>FocusFailed</c> naming the window that holds the foreground.
    /// </summary>
    public nint FocusWindow(nint handle)
    {
        ValidateHandle(handle);
        InputBoundary.ThrowIfBlocked(handle);
        UiaCall.ThrowIfAbandoned();

        var minimized = NativeMethods.IsIconic(handle);
        var foreground = NativeMethods.GetForegroundWindow();
        if (foreground == handle && !minimized)
            return Noted(VerifyForeground(handle, switched: false, NativeMethods.GetForegroundWindow, Thread.Sleep));

        // Restoring and raising a window waits for its application.
        if (!Answers(handle, TargetAnswerMs))
        {
            ValidateHandle(handle); // it may have closed meanwhile
            throw new ToolException(ErrorCodes.Timeout, "The window does not respond, so it was not brought to the front. It may be busy, hung or crashed: check relatedWindows for a dialog or an error report.", RelatedWindows.Explain(handle));
        }
        UiaCall.ThrowIfAbandoned();

        if (minimized)
            NativeMethods.ShowWindow(handle, NativeMethods.SW_RESTORE);

        foreground = NativeMethods.GetForegroundWindow(); // the answer can take seconds
        if (foreground == handle)
            return Noted(VerifyForeground(handle, switched: false, NativeMethods.GetForegroundWindow, Thread.Sleep));

        var foregroundThread = NativeMethods.GetWindowThreadProcessId(foreground, out _);
        var targetThread = NativeMethods.GetWindowThreadProcessId(handle, out _);
        var currentThread = NativeMethods.GetCurrentThreadId();

        // Threads that share their input wait for each other. Next to an application that hangs, this call would block and
        // the target would stay in the background. Then the unlock taps below have to be enough.
        var frontAnswers = Answers(foreground, FrontAnswerMs);
        var attachedCurrent = frontAnswers && NativeMethods.AttachThreadInput(currentThread, foregroundThread, true);
        var attachedTarget = frontAnswers && NativeMethods.AttachThreadInput(targetThread, foregroundThread, true);

        // Each of these calls can still block on an application that begins to hang now.
        bool Switch()
        {
            UiaCall.ThrowIfAbandoned();
            return NativeMethods.SetForegroundWindow(handle);
        }

        try
        {
            UiaCall.ThrowIfAbandoned();
            NativeMethods.ShowWindow(handle, NativeMethods.SW_SHOW);
            UiaCall.ThrowIfAbandoned();
            NativeMethods.BringWindowToTop(handle);

            // Windows may refuse the switch until this process has sent input (the foreground lock). Alt comes last:
            // an Alt tap can move the focus to the app's menu bar, and the next keys would then pick menu items.
            if (!Switch())
            {
                SendUnlockTap(withAlt: false);
                if (!Switch())
                {
                    SendUnlockTap(withAlt: true);
                    Switch();
                }
            }
        }
        finally
        {
            if (attachedTarget)
                _ = NativeMethods.AttachThreadInput(targetThread, foregroundThread, false);
            if (attachedCurrent)
                _ = NativeMethods.AttachThreadInput(currentThread, foregroundThread, false);
        }

        // Without shared input Windows finishes the switch a moment later.
        if (!attachedCurrent)
            SpinWait.SpinUntil(() => NativeMethods.GetForegroundWindow() == handle, UnsharedSwitchMs);

        return Noted(VerifyForeground(handle, switched: true, NativeMethods.GetForegroundWindow, Thread.Sleep));
    }

    /// <summary>Whether the application handles messages, now or within <paramref name="timeoutMs"/>.</summary>
    private static bool Answers(nint window, uint timeoutMs) =>
        window != 0 && NativeMethods.SendMessageTimeoutW(window, NativeMethods.WM_NULL, 0, 0, 0, timeoutMs, out _) != 0;

    /// <summary>The target may be busy, for example because it has only just started.</summary>
    private const uint TargetAnswerMs = 5000;

    /// <summary>Short, because the switch also works without the window in front.</summary>
    private const uint FrontAnswerMs = 250;

    private const int UnsharedSwitchMs = 1000;

    private static nint Noted(nint window)
    {
        ActionEffects.NoteBroughtToFront(window);
        return window;
    }

    /// <summary>
    /// Checks that <paramref name="handle"/> holds the foreground and, after a switch, that it still does
    /// <see cref="SettleRecheckMs"/> later. Returns the foreground HWND or throws <c>FocusFailed</c> with
    /// <c>foregroundHwnd</c> / <c>foregroundTitle</c> of the window that does.
    /// </summary>
    internal static nint VerifyForeground(nint handle, bool switched, Func<nint> foreground, Action<int> sleep)
    {
        var now = foreground();
        if (now != handle)
            throw FocusFailed(now, "Could not bring window to foreground.");

        if (switched)
        {
            sleep(SettleRecheckMs);
            now = foreground();
            if (now != handle)
                throw FocusFailed(now, $"Window lost the foreground within {SettleRecheckMs} ms of the switch.");
        }

        return now;
    }

    private static ToolException FocusFailed(nint foreground, string message) =>
        new(ErrorCodes.FocusFailed, message, new Dictionary<string, object?>
        {
            ["foregroundHwnd"] = (int)foreground,
            ["foregroundTitle"] = foreground == 0 ? string.Empty : GetWindowTitle(foreground)
        });

    /// <summary>
    /// Launches and returns the launched window (ADR-0002 B5). Windows that existed before the launch are skipped while
    /// waiting, so the result is a new window with <c>IsNew = true</c>. If none appears within
    /// <paramref name="waitForWindowMs"/>, an existing window of the expected process is returned with
    /// <c>IsNew = false</c>, else <c>Timeout</c>. A window <paramref name="isProtected"/> reports is never returned.
    /// A new window is returned once it is ready, see <see cref="WaitForLaunchedWindow"/>.
    /// </summary>
    public LaunchResult LaunchApp(string? path, string? appUserModelId, string? args, int waitForWindowMs, Func<nint, bool>? isProtected = null)
    {
        if (string.IsNullOrWhiteSpace(path) && string.IsNullOrWhiteSpace(appUserModelId))
            throw new ToolException(ErrorCodes.InvalidArgument, "Either path or appUserModelId is required.");

        isProtected ??= _ => false;
        var before = TopLevelHandles();

        Process? process = null;
        var shellUriLaunch = IsShellUri(path);
        UiaCall.ThrowIfAbandoned();
        try
        {
            if (!string.IsNullOrWhiteSpace(path))
            {
                var startInfo = new ProcessStartInfo { UseShellExecute = true };

                if (IsSettingsPath(path))
                {
                    startInfo.FileName = "explorer.exe";
                    startInfo.Arguments = path;
                }
                else
                {
                    startInfo.FileName = path;
                    startInfo.Arguments = args ?? string.Empty;
                }

                process = Process.Start(startInfo);
            }
            else
            {
                process = Process.Start(new ProcessStartInfo
                {
                    FileName = $"shell:AppsFolder\\{appUserModelId}",
                    UseShellExecute = true
                });
            }
        }
        catch (Exception ex)
        {
            throw new ToolException(ErrorCodes.LaunchFailed, $"Failed to launch application: {ex.Message}");
        }

        // Not a clear failure: a running process may have taken over the launch.
        if (process is null && !shellUriLaunch)
            throw new ToolException(ErrorCodes.LaunchFailed, "Process.Start returned null.").AfterActing();

        var processId = process?.Id ?? -1;
        var processNameHint = process is null ? string.Empty : SafeProcessName(process);

        LaunchResult? FindNew()
        {
            UiaCall.ThrowIfAbandoned();
            var windows = ListWindows(null, includeMinimized: true);
            var match = ChooseLaunchWindow(windows, before, isProtected, DescribeWindow, allowExisting: false, path, appUserModelId, processId, processNameHint);
            if (match is not null)
                return match;

            try
            {
                if (processId > 0 &&
                    !RunsInFrame(path) &&
                    process is not null &&
                    !process.HasExited &&
                    process.MainWindowHandle != IntPtr.Zero &&
                    !before.Contains((int)process.MainWindowHandle) &&
                    !isProtected(process.MainWindowHandle) &&
                    WindowArea(process.MainWindowHandle) > 0)
                {
                    var handle = process.MainWindowHandle;
                    return new LaunchResult
                    {
                        Handle = (int)handle,
                        Title = GetWindowTitle(handle),
                        Pid = processId
                    };
                }
            }
            catch (InvalidOperationException)
            {
                // Launcher process may exit before the real app window appears.
            }

            return null;
        }

        var clock = Stopwatch.StartNew();
        var launched = WaitForLaunchedWindow(FindNew, handle => DescribeLaunch(handle), () => clock.ElapsedMilliseconds, Thread.Sleep, waitForWindowMs,
            expectFrame: RunsInFrame(path));
        if (launched is not null)
            return launched;

        var existing = ChooseLaunchWindow(ListWindows(null, includeMinimized: true), before, isProtected, DescribeWindow, allowExisting: true,
            path, appUserModelId, processId, processNameHint);
        if (existing is not null)
            return existing;

        throw new ToolException(ErrorCodes.Timeout, "Application launched but no new window appeared within waitForWindowMs, and no existing window of the expected process was found.").AfterActing();
    }

    private const int ReadyWaitMs = 3000;
    private const int BackgroundWaitMs = 500;

    /// <param name="Focus">The control of this window that has the keyboard focus, or 0.</param>
    internal readonly record struct LaunchState(bool IsRoot, bool IsCloaked, bool IsFrame, bool HoldsApp, bool IsForeground, nint Focus);

    /// <summary>
    /// Waits for a new window and then until it is ready: an app frame has to hold its app, and a window in the
    /// foreground needs the focus on the same control in two checks in a row. A window in the background gets
    /// <see cref="BackgroundWaitMs"/> to come to the front. The window is looked up again each time, because Calculator's
    /// own window moves into a frame. After <see cref="ReadyWaitMs"/>, or at the end of <paramref name="waitMs"/>, the
    /// window is returned as it is: some never take the focus.
    /// </summary>
    /// <param name="expectFrame">The app is known to run inside an app frame, so its own window is not ready.</param>
    internal static LaunchResult? WaitForLaunchedWindow(Func<LaunchResult?> find, Func<int, LaunchState> describe, Func<long> elapsedMs,
        Action<int> sleep, int waitMs, bool expectFrame = false)
    {
        LaunchResult? found = null;
        (int Handle, bool IsForeground, nint Focus)? previous = null;
        long sameSince = 0, readyBy = 0;
        var window = 0;
        while (elapsedMs() < waitMs)
        {
            found = find();
            if (found is null)
            {
                previous = null;
                sleep(200);
                continue;
            }

            var now = elapsedMs();
            if (found.Handle != window)
                (window, readyBy) = (found.Handle, now + ReadyWaitMs);
            if (now >= readyBy)
                return found;

            var state = describe(found.Handle);
            (int, bool, nint)? current = null;
            if (state is { IsRoot: true, IsCloaked: false })
            {
                if (state is { IsFrame: true, HoldsApp: true })
                    return found;
                if (!state.IsFrame && !expectFrame && (!state.IsForeground || state.Focus != 0))
                    current = (found.Handle, state.IsForeground, state.Focus);
            }

            if (current != previous)
                sameSince = now;
            else if (current is not null && (state.IsForeground || now - sameSince >= BackgroundWaitMs))
                return found;
            previous = current;
            sleep(100);
        }

        return found;
    }

    private static LaunchState DescribeLaunch(nint hwnd)
    {
        NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
        var frame = GetProcessName((int)pid).Equals(FrameHostProcess, StringComparison.OrdinalIgnoreCase);
        var foreground = NativeMethods.GetForegroundWindow() == hwnd;

        // Thread 0 is the one that gets the keys. The owner thread of a console window is not the one Windows reports.
        nint focus = 0;
        if (foreground)
        {
            var info = new NativeMethods.GUITHREADINFO { cbSize = Marshal.SizeOf<NativeMethods.GUITHREADINFO>() };
            if (NativeMethods.GetGUIThreadInfo(0, ref info) && info.hwndFocus != 0 &&
                NativeMethods.GetAncestor(info.hwndFocus, NativeMethods.GA_ROOT) == hwnd)
                focus = info.hwndFocus;
        }

        return new LaunchState(NativeMethods.GetAncestor(hwnd, NativeMethods.GA_ROOT) == hwnd, IsCloaked(hwnd), frame,
            frame && HostedProcessName(hwnd, (int)pid) is not null, foreground, focus);
    }

    /// <summary>Every top-level window, visible or not, so a window shown later is not mistaken for a new one.</summary>
    internal static HashSet<int> TopLevelHandles()
    {
        var handles = new HashSet<int>();
        NativeMethods.EnumWindows((hWnd, _) =>
        {
            handles.Add((int)hWnd);
            return true;
        }, IntPtr.Zero);
        return handles;
    }

    /// <summary>
    /// Picks the launched window from <paramref name="windows"/>, skipping protected and zero-size ones. With
    /// <paramref name="allowExisting"/> false only windows absent from <paramref name="before"/> count. With it true
    /// (the fallback after the wait) a new window still wins; only without one does a window of the expected process
    /// count, marked <c>IsNew = false</c>. The title hint is not used for that one, since a title alone does not show
    /// which process owns the window.
    /// </summary>
    internal static LaunchResult? ChooseLaunchWindow(IReadOnlyList<WindowInfo> windows, IReadOnlySet<int> before, Func<nint, bool> isProtected,
        Func<WindowInfo, WindowTraits> describe, bool allowExisting, string? path, string? appUserModelId, int launcherPid, string processNameHint)
    {
        var created = Find(existing: false);
        if (created is not null || !allowExisting)
            return created;

        return Find(existing: true) is { } match
            ? new LaunchResult { Handle = match.Handle, Title = match.Title, Pid = match.Pid, IsNew = false }
            : null;

        LaunchResult? Find(bool existing)
        {
            var candidates = RankLaunchCandidates(windows
                .Where(w => !isProtected(w.Handle) && before.Contains(w.Handle) == existing)
                .Select(w => (w, describe(w))));
            return FindLaunchedWindow(candidates, w => describe(w).HostedProcess, path, appUserModelId, launcherPid, processNameHint, existing);
        }
    }

    /// <summary>What tells an app's main window from its helper windows.</summary>
    /// <param name="HostedProcess">For an app frame host window, the process of the app inside it; null when unknown.</param>
    internal readonly record struct WindowTraits(long Area, bool IsCloaked, bool IsToolWindow, bool HasTitle, string? HostedProcess = null);

    /// <summary>
    /// Drops zero-size windows and puts the most likely main window first. Foreground ranks above area because apps
    /// that restore a session (Windows 11 Notepad) open older, larger windows next to the new one.
    /// </summary>
    internal static IReadOnlyList<WindowInfo> RankLaunchCandidates(IEnumerable<(WindowInfo Window, WindowTraits Traits)> candidates) =>
        candidates
            .Where(c => c.Traits.Area > 0)
            .OrderBy(c => c.Traits.IsCloaked)
            .ThenBy(c => c.Traits.IsToolWindow)
            .ThenByDescending(c => c.Traits.HasTitle)
            .ThenBy(c => c.Window.IsMinimized)
            .ThenByDescending(c => c.Window.IsForeground)
            .ThenByDescending(c => c.Traits.Area)
            .ThenByDescending(c => c.Window.Handle)
            .Select(c => c.Window)
            .ToList();

    internal static WindowTraits DescribeWindow(WindowInfo window)
    {
        nint hwnd = window.Handle;
        var toolWindow = (NativeMethods.GetWindowLongW(hwnd, NativeMethods.GWL_EXSTYLE) & NativeMethods.WS_EX_TOOLWINDOW) != 0;
        // ListWindows shows the process name for an untitled window, so read the real title.
        return new WindowTraits(WindowArea(hwnd), IsCloaked(hwnd), toolWindow, !string.IsNullOrWhiteSpace(GetWindowTitle(hwnd)),
            IsFrameHost(window) ? HostedProcessName(hwnd, window.Pid) : null);
    }

    internal static bool IsCloaked(nint hwnd) =>
        NativeMethods.DwmGetWindowAttribute(hwnd, NativeMethods.DWMWA_CLOAKED, out int value, sizeof(int)) == 0 && value != 0;

    private static unsafe string MonitorDeviceName(nint hwnd)
    {
        var info = new NativeMethods.MONITORINFOEX { cbSize = sizeof(NativeMethods.MONITORINFOEX) };
        var monitor = NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
        return NativeMethods.GetMonitorInfoW(monitor, ref info) ? new string(info.szDevice) : string.Empty;
    }

    private const string FrameHostProcess = "ApplicationFrameHost";

    private static bool IsFrameHost(WindowInfo window) =>
        window.ProcessName.Equals(FrameHostProcess, StringComparison.OrdinalIgnoreCase);

    /// <summary>The app's own window is a child of the frame and belongs to the app's process.</summary>
    private static string? HostedProcessName(nint frame, int framePid)
    {
        string? name = null;
        NativeMethods.EnumChildWindows(frame, (child, _) =>
        {
            NativeMethods.GetWindowThreadProcessId(child, out var pid);
            if (pid == 0 || (int)pid == framePid)
                return true;
            name = GetProcessName((int)pid);
            return string.IsNullOrEmpty(name);
        }, IntPtr.Zero);
        return string.IsNullOrEmpty(name) ? null : name;
    }

    private static long WindowArea(nint hwnd) =>
        NativeMethods.GetWindowRect(hwnd, out var r)
            ? (long)Math.Max(0, r.Right - r.Left) * Math.Max(0, r.Bottom - r.Top)
            : 0;

    /// <param name="windows">Candidates, best first (<see cref="RankLaunchCandidates"/>).</param>
    /// <param name="existing">The candidates were open before the launch, so only the exact process counts: a similar name, a title or an
    /// unidentified frame is not enough.</param>
    private static LaunchResult? FindLaunchedWindow(IReadOnlyList<WindowInfo> windows, Func<WindowInfo, string?> hostedProcess, string? path,
        string? appUserModelId, int launcherPid, string processNameHint, bool existing)
    {

        var byLauncherPid = launcherPid > 0
            ? windows.FirstOrDefault(w => w.Pid == launcherPid)
            : null;
        if (byLauncherPid is not null)
            return ToLaunchResult(byLauncherPid);

        var expectedProcess = ResolveExpectedProcessName(path, appUserModelId, processNameHint);
        if (!string.IsNullOrEmpty(expectedProcess))
        {
            var byProcess = windows.FirstOrDefault(w => existing
                ? IsExactProcess(w.ProcessName, path, expectedProcess)
                : w.ProcessName.Contains(expectedProcess, StringComparison.OrdinalIgnoreCase));

            if (byProcess is not null)
                return ToLaunchResult(byProcess);
        }

        if (RunsInFrame(path))
        {
            var app = IsSettingsPath(path) ? "SystemSettings" : "Calc";
            // A frame that has just opened may not hold its app's window yet.
            var frameHost = windows.FirstOrDefault(w => IsFrameHost(w) &&
                (hostedProcess(w) is { } hosted
                    ? existing ? IsExactProcess(hosted, path, app) : hosted.Contains(app, StringComparison.OrdinalIgnoreCase)
                    : !existing));

            if (frameHost is not null)
                return ToLaunchResult(frameHost);
        }

        var titleHint = existing ? null : ResolveTitleHint(path);
        if (!string.IsNullOrEmpty(titleHint))
        {
            var byTitle = windows.FirstOrDefault(w => w.Title.Contains(titleHint, StringComparison.OrdinalIgnoreCase));

            if (byTitle is not null)
                return ToLaunchResult(byTitle);
        }

        return null;
    }

    /// <summary>Whether <paramref name="processName"/> is the app that was launched, for a window that was already open.</summary>
    private static bool IsExactProcess(string processName, string? path, string expected)
    {
        // A shell: path or an AUMID names a package, and the launcher's name is the shell's: neither identifies the process.
        if (string.IsNullOrWhiteSpace(path) || (IsShellUri(path) && !IsSettingsPath(path)))
            return false;

        // calc.exe only starts the Calculator app and exits.
        if (expected.Equals("calc", StringComparison.OrdinalIgnoreCase))
            expected = "CalculatorApp";

        return processName.Equals(expected, StringComparison.OrdinalIgnoreCase);
    }

    private static LaunchResult ToLaunchResult(WindowInfo window) =>
        new() { Handle = window.Handle, Title = window.Title, Pid = window.Pid };

    private static string? ResolveExpectedProcessName(string? path, string? appUserModelId, string processNameHint)
    {
        // wt.exe only starts WindowsTerminal.exe and exits, so its own name never owns the window.
        if (IsWindowsTerminalPath(path))
            return "WindowsTerminal";

        // Settings is opened through explorer.exe, so the hint would name File Explorer.
        if (IsSettingsPath(path))
            return "SystemSettings";

        if (!string.IsNullOrWhiteSpace(processNameHint))
            return processNameHint;

        if (string.IsNullOrWhiteSpace(path))
            return null;

        return Path.GetFileNameWithoutExtension(path).ToLowerInvariant() switch
        {
            "calc" => "CalculatorApp",
            "notepad" => "Notepad",
            "explorer" => "explorer",
            _ => Path.GetFileNameWithoutExtension(path)
        };
    }

    private static string? ResolveTitleHint(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        if (path.StartsWith("ms-settings", StringComparison.OrdinalIgnoreCase))
            return "settings";

        return Path.GetFileNameWithoutExtension(path).ToLowerInvariant() switch
        {
            "calc" => "calc",
            "notepad" => "notepad",
            "explorer" => "explorer",
            _ => null
        };
    }

    private static bool IsCalculatorPath(string? path) =>
        !string.IsNullOrWhiteSpace(path) &&
        Path.GetFileName(path).ToLowerInvariant() is "calc" or "calc.exe"; // not calc.xlsx

    /// <summary>The app is a guest in an app frame window, which the launched process does not own.</summary>
    internal static bool RunsInFrame(string? path) => IsCalculatorPath(path) || IsSettingsPath(path);

    private static bool IsWindowsTerminalPath(string? path) =>
        !string.IsNullOrWhiteSpace(path) &&
        Path.GetFileNameWithoutExtension(path).Equals("wt", StringComparison.OrdinalIgnoreCase);

    private static bool IsSettingsPath(string? path) =>
        !string.IsNullOrWhiteSpace(path) &&
        path.StartsWith("ms-settings", StringComparison.OrdinalIgnoreCase);

    private static bool IsShellUri(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        if (IsSettingsPath(path))
            return true;

        return path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase);
    }

    public static string GetWindowClassName(nint handle)
    {
        Span<char> name = stackalloc char[256];
        var length = NativeMethods.GetClassNameW(handle, name, name.Length);
        return length > 0 ? new string(name[..length]) : string.Empty;
    }

    public static string GetWindowTitle(nint handle)
    {
        var length = NativeMethods.GetWindowTextLengthW(handle);
        if (length <= 0)
            return string.Empty;

        // Another application chooses the length, so a long title must not go on the stack.
        Span<char> buffer = length < 512 ? stackalloc char[length + 1] : new char[length + 1];
        _ = NativeMethods.GetWindowTextW(handle, buffer, buffer.Length);
        return buffer[..length].ToString();
    }

    private static string SafeProcessName(Process process)
    {
        try
        {
            return process.ProcessName;
        }
        catch (InvalidOperationException)
        {
            return string.Empty;
        }
    }

    /// <summary>Taps an unassigned key, alone or inside an Alt tap, so Windows lets this process switch windows.</summary>
    private static void SendUnlockTap(bool withAlt)
    {
        UiaCall.ThrowIfAbandoned();
        InputBoundary.ThrowIfInteractiveDesktop();

        NativeMethods.INPUT[] tap = [Key(NativeMethods.VK_UNASSIGNED, 0), Key(NativeMethods.VK_UNASSIGNED, NativeMethods.KEYEVENTF_KEYUP)];
        NativeMethods.INPUT[] inputs = withAlt
            ? [Key(NativeMethods.VK_MENU, 0), .. tap, Key(NativeMethods.VK_MENU, NativeMethods.KEYEVENTF_KEYUP)]
            : tap;
        _ = NativeMethods.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<NativeMethods.INPUT>());

        static NativeMethods.INPUT Key(ushort vk, uint flags) => new()
        {
            Type = NativeMethods.INPUT_KEYBOARD,
            U = new NativeMethods.InputUnion { Keyboard = new NativeMethods.KEYBDINPUT { wVk = vk, dwFlags = flags } }
        };
    }

    internal static string GetProcessName(int pid)
    {
        try
        {
            return Process.GetProcessById(pid).ProcessName;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static bool MatchesFilter(string? filter, string title, string processName)
    {
        if (string.IsNullOrWhiteSpace(filter))
            return true;

        return title.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
               processName.Contains(filter, StringComparison.OrdinalIgnoreCase);
    }
}
