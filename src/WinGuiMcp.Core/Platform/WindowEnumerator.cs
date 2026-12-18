using System.Diagnostics;
using System.Runtime.InteropServices;
using WinGuiMcp.Common;
using WinGuiMcp.Perception;

namespace WinGuiMcp.Platform;

public sealed class WindowEnumerator
{
    public void ValidateHandle(nint handle)
    {
        if (handle == 0)
            throw new ToolException(ErrorCodes.InvalidArgument, "handle must be a non-zero HWND integer.");
        if (!NativeMethods.IsWindow(handle))
            throw new ToolException(ErrorCodes.WindowGone, "Window handle is no longer valid.");
    }

    public IReadOnlyList<WindowInfo> ListWindows(string? filter, bool includeMinimized)
    {
        var foreground = NativeMethods.GetForegroundWindow();
        var results = new List<WindowInfo>();

        NativeMethods.EnumWindows((hWnd, _) =>
        {
            if (hWnd == NativeMethods.GetShellWindow())
                return true;

            if (!NativeMethods.IsWindowVisible(hWnd))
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

            results.Add(new WindowInfo
            {
                Handle = (int)hWnd,
                Title = title,
                ProcessName = processName,
                Pid = (int)pid,
                IsForeground = hWnd == foreground,
                IsMinimized = minimized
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

        if (NativeMethods.IsIconic(handle))
            NativeMethods.ShowWindow(handle, NativeMethods.SW_RESTORE);

        var foreground = NativeMethods.GetForegroundWindow();
        if (foreground == handle)
            return VerifyForeground(handle, switched: false, NativeMethods.GetForegroundWindow, Thread.Sleep);

        var foregroundThread = NativeMethods.GetWindowThreadProcessId(foreground, out _);
        var targetThread = NativeMethods.GetWindowThreadProcessId(handle, out _);
        var currentThread = NativeMethods.GetCurrentThreadId();

        _ = NativeMethods.AttachThreadInput(currentThread, foregroundThread, true);
        _ = NativeMethods.AttachThreadInput(targetThread, foregroundThread, true);

        try
        {
            NativeMethods.ShowWindow(handle, NativeMethods.SW_SHOW);
            NativeMethods.BringWindowToTop(handle);

            // Windows may refuse the switch until this process has sent input (the foreground lock). Alt comes last:
            // an Alt tap can move the focus to the app's menu bar, and the next keys would then pick menu items.
            if (!NativeMethods.SetForegroundWindow(handle))
            {
                SendUnlockTap(withAlt: false);
                if (!NativeMethods.SetForegroundWindow(handle))
                {
                    SendUnlockTap(withAlt: true);
                    NativeMethods.SetForegroundWindow(handle);
                }
            }
        }
        finally
        {
            _ = NativeMethods.AttachThreadInput(targetThread, foregroundThread, false);
            _ = NativeMethods.AttachThreadInput(currentThread, foregroundThread, false);
        }

        return VerifyForeground(handle, switched: true, NativeMethods.GetForegroundWindow, Thread.Sleep);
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
    /// </summary>
    public LaunchResult LaunchApp(string? path, string? appUserModelId, string? args, int waitForWindowMs, Func<nint, bool>? isProtected = null)
    {
        if (string.IsNullOrWhiteSpace(path) && string.IsNullOrWhiteSpace(appUserModelId))
            throw new ToolException(ErrorCodes.InvalidArgument, "Either path or appUserModelId is required.");

        isProtected ??= _ => false;
        var before = TopLevelHandles();

        Process? process = null;
        var shellUriLaunch = IsShellUri(path);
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

        if (process is null && !shellUriLaunch)
            throw new ToolException(ErrorCodes.LaunchFailed, "Process.Start returned null.");

        var processId = process?.Id ?? -1;
        var processNameHint = process is null ? string.Empty : SafeProcessName(process);

        var deadline = DateTime.UtcNow.AddMilliseconds(waitForWindowMs);
        while (DateTime.UtcNow < deadline)
        {
            var windows = ListWindows(null, includeMinimized: true);
            var match = ChooseLaunchWindow(windows, before, isProtected, allowExisting: false, path, appUserModelId, processId, processNameHint);
            if (match is not null)
                return match;

            try
            {
                if (processId > 0 &&
                    !PreferProcessDiscovery(path) &&
                    process is not null &&
                    !process.HasExited &&
                    process.MainWindowHandle != IntPtr.Zero &&
                    !before.Contains((int)process.MainWindowHandle) &&
                    !isProtected(process.MainWindowHandle))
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

            Thread.Sleep(200);
        }

        var existing = ChooseLaunchWindow(ListWindows(null, includeMinimized: true), before, isProtected, allowExisting: true,
            path, appUserModelId, processId, processNameHint);
        if (existing is not null)
            return existing;

        throw new ToolException(ErrorCodes.Timeout, "Application launched but no new window appeared within waitForWindowMs, and no existing window of the expected process was found.");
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
    /// Picks the launched window from <paramref name="windows"/>, skipping protected ones. With
    /// <paramref name="allowExisting"/> false only windows absent from <paramref name="before"/> count. With it true
    /// (the fallback after the wait) windows of the expected process count too, marked <c>IsNew = false</c>; the
    /// title hint is not used then, since a title alone does not show which process owns the window.
    /// </summary>
    internal static LaunchResult? ChooseLaunchWindow(IReadOnlyList<WindowInfo> windows, IReadOnlySet<int> before, Func<nint, bool> isProtected,
        bool allowExisting, string? path, string? appUserModelId, int launcherPid, string processNameHint)
    {
        var candidates = windows.Where(w => !isProtected(w.Handle) && (allowExisting || !before.Contains(w.Handle))).ToList();
        var match = FindLaunchedWindow(candidates, path, appUserModelId, launcherPid, processNameHint, useTitleHint: !allowExisting);
        if (match is null)
            return null;
        return before.Contains(match.Handle)
            ? new LaunchResult { Handle = match.Handle, Title = match.Title, Pid = match.Pid, IsNew = false }
            : match;
    }

    private static LaunchResult? FindLaunchedWindow(IReadOnlyList<WindowInfo> windows, string? path, string? appUserModelId, int launcherPid,
        string processNameHint, bool useTitleHint)
    {

        var byLauncherPid = launcherPid > 0
            ? windows.FirstOrDefault(w => w.Pid == launcherPid)
            : null;
        if (byLauncherPid is not null)
            return ToLaunchResult(byLauncherPid);

        var expectedProcess = ResolveExpectedProcessName(path, appUserModelId, processNameHint);
        if (!string.IsNullOrEmpty(expectedProcess))
        {
            var byProcess = windows
                .Where(w => w.ProcessName.Equals(expectedProcess, StringComparison.OrdinalIgnoreCase) ||
                            w.ProcessName.Contains(expectedProcess, StringComparison.OrdinalIgnoreCase))
                .OrderBy(w => w.IsMinimized)
                .ThenByDescending(w => w.IsForeground)
                .ThenByDescending(w => w.Handle)
                .FirstOrDefault();

            if (byProcess is not null)
                return ToLaunchResult(byProcess);
        }

        if (IsCalculatorPath(path) || IsSettingsPath(path))
        {
            var frameHost = windows
                .Where(w => w.ProcessName.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
                .OrderBy(w => w.IsMinimized)
                .ThenByDescending(w => w.IsForeground)
                .FirstOrDefault();

            if (frameHost is not null)
                return ToLaunchResult(frameHost);
        }

        var titleHint = useTitleHint ? ResolveTitleHint(path) : null;
        if (!string.IsNullOrEmpty(titleHint))
        {
            var byTitle = windows
                .Where(w => w.Title.Contains(titleHint, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(w => w.IsForeground)
                .FirstOrDefault();

            if (byTitle is not null)
                return ToLaunchResult(byTitle);
        }

        return null;
    }

    private static bool PreferProcessDiscovery(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        if (path.StartsWith("ms-settings", StringComparison.OrdinalIgnoreCase))
            return true;

        var exe = Path.GetFileName(path);
        return exe.Equals("calc.exe", StringComparison.OrdinalIgnoreCase);
    }

    private static LaunchResult ToLaunchResult(WindowInfo window) =>
        new() { Handle = window.Handle, Title = window.Title, Pid = window.Pid };

    private static string? ResolveExpectedProcessName(string? path, string? appUserModelId, string processNameHint)
    {
        if (!string.IsNullOrWhiteSpace(processNameHint))
            return processNameHint;

        if (string.IsNullOrWhiteSpace(path))
            return null;

        if (path.StartsWith("ms-settings", StringComparison.OrdinalIgnoreCase))
            return "SystemSettings";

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
        Path.GetFileName(path).Equals("calc.exe", StringComparison.OrdinalIgnoreCase);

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

    public static string GetWindowTitle(nint handle)
    {
        var length = NativeMethods.GetWindowTextLengthW(handle);
        if (length <= 0)
            return string.Empty;

        Span<char> buffer = stackalloc char[length + 1];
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

    /// <summary>Taps a key that does nothing, alone or inside an Alt tap, so Windows lets this process switch windows.</summary>
    private static void SendUnlockTap(bool withAlt)
    {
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

    private static string GetProcessName(int pid)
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
