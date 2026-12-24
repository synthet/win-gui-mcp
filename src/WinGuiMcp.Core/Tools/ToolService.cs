using System.Diagnostics;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Patterns;
using WinGuiMcp.Action;
using WinGuiMcp.Capture;
using WinGuiMcp.Common;
using WinGuiMcp.Overlay;
using WinGuiMcp.Perception;
using WinGuiMcp.Platform;
using WinGuiMcp.Session;

namespace WinGuiMcp.Tools;

public sealed class ToolService
{
    private readonly SnapshotSession _session;
    private readonly WindowEnumerator _windowEnumerator;
    private readonly UiaSnapshotBuilder _snapshotBuilder;
    private readonly PatternExecutor _patternExecutor;
    private readonly InputSimulator _inputSimulator;
    private readonly WindowCapture _windowCapture;
    private readonly ProtectedWindows _protectedWindows;
    private readonly IActionIndicator? _indicator;
    public UiaDispatcher Dispatcher { get; }

    /// <summary>The only folder <see cref="ScreenshotToFile"/> writes to.</summary>
    public string CaptureRoot { get; init; } = CapturePaths.DefaultRoot;

    public ToolService(
        SnapshotSession session,
        WindowEnumerator windowEnumerator,
        UiaSnapshotBuilder snapshotBuilder,
        PatternExecutor patternExecutor,
        InputSimulator inputSimulator,
        WindowCapture windowCapture,
        UiaDispatcher? dispatcher = null,
        ProtectedWindows? protectedWindows = null,
        IActionIndicator? indicator = null)
    {
        _session = session;
        _windowEnumerator = windowEnumerator;
        _snapshotBuilder = snapshotBuilder;
        _patternExecutor = patternExecutor;
        _inputSimulator = inputSimulator;
        _windowCapture = windowCapture;
        Dispatcher = dispatcher ?? UiaDispatcher.Shared;
        Dispatcher.WorkerAbandoned += () =>
        {
            _session.InvalidateRefs();
            _snapshotBuilder.ResetAutomation();
        };
        _protectedWindows = protectedWindows ?? ProtectedWindows.None;
        _indicator = indicator;
    }

    /// <summary>ADR-0002 M6: refuse a protected target before any focus change, pattern call or input.</summary>
    private void GuardTarget(nint target, bool allowSelf, string tool)
    {
        UiaCall.SetTarget(target);
        _protectedWindows.Check(target, allowSelf, tool);
    }

    // Replaced by tests, which have no window.
    internal Func<nint, ScreenRect?> WindowArea { get; init; } = VisibleArea;

    /// <summary>
    /// Shows where an action that passed the guard is about to happen. It uses the snapshot's position, because reading
    /// the element again could block, and it never fails the action.
    /// </summary>
    private void Indicate(Func<ActionMark?> mark)
    {
        if (_indicator is null)
            return;
        try
        {
            if (mark() is { } m)
                _indicator.Show(m);
        }
        catch (Exception)
        {
            // Only the picture is missing.
        }
    }

    private void Indicate(RefEntry? entry, nint window) => Indicate(() => entry is { Bbox: { Width: > 0, Height: > 0 } box }
        ? new ActionMark(new ScreenRect(box.X, box.Y, box.Width, box.Height), Center(box))
        : WindowArea(window) is { } area ? new ActionMark(area, null) : null);

    private void Indicate(int x, int y) => Indicate(() => new ActionMark(null, new ScreenPoint(x, y)));

    /// <summary>False for a ref that the snapshot has no position for.</summary>
    private static bool HasPosition(RefEntry? entry) => entry is null or { Bbox: { Width: > 0, Height: > 0 } };

    private static ScreenPoint Center(Bbox box) => new(box.Center.X, box.Center.Y);

    private static ScreenRect? VisibleArea(nint window)
    {
        if (NativeMethods.IsIconic(window) || !NativeMethods.GetWindowRect(window, out var rect))
            return null;
        rect = WindowCapture.ExtendedFrameBounds(window) ?? rect;
        return new ScreenRect(rect.Left, rect.Top, rect.Width, rect.Height);
    }

    /// <summary>
    /// Runs an action on an element. A UIA provider that refuses a call as not valid in its current state (seen with an
    /// application that hung or crashed) surfaces as <see cref="InvalidOperationException"/>.
    /// </summary>
    private static T Refusable<T>(nint window, Func<T> action)
    {
        try
        {
            return action();
        }
        catch (InvalidOperationException ex) when (ex is not ObjectDisposedException)
        {
            throw new ToolException(ErrorCodes.InvalidState,
                "The application refused the call as not valid in its current state. Check relatedWindows for a dialog or an error report, then take a new snapshot.",
                RelatedWindows.Explain(window));
        }
    }

    /// <summary>The window that input at a screen point would reach (the foreground window when none is there).</summary>
    private static nint WindowAt(int x, int y)
    {
        var hwnd = NativeMethods.WindowFromPoint(new NativeMethods.POINT { X = x, Y = y });
        return hwnd != 0 ? hwnd : NativeMethods.GetForegroundWindow();
    }

    /// <summary>A pointer action's optional <c>handle</c> must be a live, allowed window, also when a ref is given.</summary>
    private void CheckPointerHandle(int? handle, bool allowSelf, string tool)
    {
        if (handle is null)
            return;
        _windowEnumerator.ValidateHandle(handle.Value);
        GuardTarget(handle.Value, allowSelf, tool);
    }

    internal static void EnsureRefInWindow(string refValue, nint refWindow, int? handle)
    {
        if (handle is not null && refWindow != handle.Value)
            throw new ToolException(ErrorCodes.InvalidArgument, $"ref {refValue} belongs to window {refWindow}, not to handle {handle}. Pass one of them.");
    }

    /// <summary>
    /// Sends pointer input at screen coordinates. With <paramref name="handle"/> it focuses that window first and sends
    /// only if the window still holds the foreground afterwards, else <c>FocusFailed</c>. <paramref name="guardPoints"/>
    /// runs after the focus change, because focusing can bring another window under the points.
    /// </summary>
    internal static void SendToFocusedWindow(nint? handle, Action<nint> focus, Func<nint> foreground, System.Action guardPoints, System.Action send)
    {
        if (handle is not null)
            focus(handle.Value);
        guardPoints();
        if (handle is not null)
            WindowEnumerator.VerifyForeground(handle.Value, switched: false, foreground, Thread.Sleep);
        send();
    }

    public object ListWindows(string? filter, bool includeMinimized)
    {
        _session.EnsureNotExpired();
        _session.TouchActivity();

        var windows = _windowEnumerator.ListWindows(filter, includeMinimized)
            .Select(w => new
            {
                handle = w.Handle,
                title = w.Title,
                processName = w.ProcessName,
                pid = w.Pid,
                isForeground = w.IsForeground,
                isMinimized = w.IsMinimized,
                rect = w.Rect,
                monitor = w.Monitor,
                dpi = w.Dpi,
                isCloaked = w.IsCloaked
            });

        return new { ok = true, windows };
    }

    public object LaunchApp(string? path, string? appUserModelId, string? args, int waitForWindowMs)
    {
        _session.EnsureNotExpired();
        var result = _windowEnumerator.LaunchApp(path, appUserModelId, args, waitForWindowMs, _protectedWindows.IsProtected);
        return new { ok = true, handle = result.Handle, title = result.Title, pid = result.Pid, isNew = result.IsNew };
    }

    public object FocusWindow(int handle)
    {
        _session.EnsureNotExpired();
        _windowEnumerator.ValidateHandle(handle);
        var foreground = _windowEnumerator.FocusWindow(handle);
        _session.TouchActivity();
        return new
        {
            ok = true,
            handle,
            focused = true,
            foregroundHwnd = (int)foreground,
            foregroundTitle = WindowEnumerator.GetWindowTitle(foreground)
        };
    }

    public object CloseWindow(int handle, bool allowSelf = false)
    {
        _session.EnsureNotExpired();
        _windowEnumerator.ValidateHandle(handle);
        GuardTarget(handle, allowSelf, "close_window");
        InputBoundary.ThrowIfBlocked((nint)handle);
        Indicate(null, handle);

        var method = CloseWith(handle, () => _snapshotBuilder.Automation.FromHandle((nint)handle),
            () => NativeMethods.PostMessageW((nint)handle, NativeMethods.WM_CLOSE, 0, 0));

        _session.TouchActivity();
        return new { ok = true, handle, method };
    }

    /// <summary>
    /// Closes through WindowPattern, or with <paramref name="postClose"/> (WM_CLOSE) when the window does not support it or
    /// refuses. Not after a UIA timeout: the application hangs, and it may still carry out the first call.
    /// </summary>
    internal static string CloseWith(nint handle, Func<AutomationElement?> attach, System.Action postClose)
    {
        IWindowPattern? window = null;
        try
        {
            window = attach()?.Patterns.Window.Pattern; // not IsSupported, which is false after a timeout too
        }
        catch (Exception ex) when (UiaCall.IsTimeout(ex))
        {
            UiaCall.ThrowIfAbandoned();
            throw UiaSnapshotBuilder.NotAnswering(handle); // nothing was sent yet
        }
        catch (Exception ex) when (UiaCall.MayGoOnAfter(ex)) { }

        UiaCall.ThrowIfAbandoned();
        if (window is not null)
        {
            try
            {
                window.Close();
                return "WindowPattern";
            }
            catch (Exception ex) when (UiaCall.MayGoOnAfter(ex)) { }
        }

        UiaCall.ThrowIfAbandoned();
        postClose();
        return "WM_CLOSE";
    }

    public object SetWindowState(int handle, string state, int? x = null, int? y = null, int? width = null, int? height = null, bool allowSelf = false)
    {
        _session.EnsureNotExpired();
        _windowEnumerator.ValidateHandle(handle);
        GuardTarget(handle, allowSelf, "set_window_state");
        InputBoundary.ThrowIfBlocked((nint)handle);

        var normState = (state ?? "normal").ToLowerInvariant();
        var cmd = normState switch
        {
            "minimize" or "minimized" => NativeMethods.SW_MINIMIZE,
            "maximize" or "maximized" => NativeMethods.SW_MAXIMIZE,
            "restore" or "normal" => NativeMethods.SW_RESTORE,
            _ => throw new ToolException(ErrorCodes.InvalidArgument, $"Invalid window state '{state}'. Expected minimize, maximize, restore, or normal.")
        };

        UiaCall.ThrowIfAbandoned();
        Indicate(null, handle);
        NativeMethods.ShowWindow((nint)handle, cmd);

        if (x.HasValue || y.HasValue || width.HasValue || height.HasValue)
        {
            if (!NativeMethods.GetWindowRect((nint)handle, out var rect))
                throw new ToolException(ErrorCodes.InternalError, "Could not read current window bounds.");

            var nx = x ?? rect.Left;
            var ny = y ?? rect.Top;
            var nw = width ?? rect.Width;
            var nh = height ?? rect.Height;
            if (nw <= 0 || nh <= 0)
                throw new ToolException(ErrorCodes.InvalidArgument, "Window width and height must be positive.");

            UiaCall.ThrowIfAbandoned();
            NativeMethods.MoveWindow((nint)handle, nx, ny, nw, nh, true);
        }

        _session.TouchActivity();
        return new { ok = true, handle, state = normState };
    }

    public object GetActiveModal(int handle)
    {
        _session.EnsureNotExpired();
        _windowEnumerator.ValidateHandle(handle);
        _session.TouchActivity();

        var hwnd = (nint)handle;
        var isMainEnabled = NativeMethods.IsWindowEnabled(hwnd);
        var popup = NativeMethods.GetLastActivePopup(hwnd);
        var hasPopup = popup != 0 && popup != hwnd && NativeMethods.IsWindow(popup) && NativeMethods.IsWindowVisible(popup);
        // A dialog without an owner is neither the active popup nor a reason to disable the main window.
        var candidates = RelatedWindows.OfSameApp(hwnd);

        return new
        {
            ok = true,
            handle,
            isMainWindowEnabled = isMainEnabled,
            hasModal = hasPopup || !isMainEnabled || candidates.Count > 0,
            modalHandle = hasPopup ? (int?)popup : null,
            modalTitle = hasPopup ? WindowEnumerator.GetWindowTitle(popup) : null,
            candidates
        };
    }

    public SnapshotEnvelope Snapshot(
        int handle,
        string scope,
        string detail,
        bool includeOffscreen,
        string? rootRef = null,
        int maxDepth = 32)
    {
        _session.EnsureNotExpired();
        _windowEnumerator.ValidateHandle(handle);
        return _snapshotBuilder.Build(_session, handle, scope, detail, includeOffscreen, rootRef, maxDepth);
    }

    public object FindElement(int handle, string by, string value, int nth, string match)
    {
        _session.EnsureNotExpired();
        _windowEnumerator.ValidateHandle(handle);

        var windowIndex = _session.TryGetWindowIndex(handle);
        if (windowIndex is null || _session.GetCurrentSnapshotId(windowIndex.Value) is null)
            Snapshot(handle, "window", "control", includeOffscreen: false);

        var registeredIndex = _session.RegisterWindow(handle);
        var snapshotId = _session.GetCurrentSnapshotId(registeredIndex)!;

        var entry = _session.RefTable.FindElement(registeredIndex, snapshotId.Value, by, value, match, nth);
        return new { ok = true, entry.Ref, role = entry.Node.Role, name = entry.Node.Name };
    }

    public GetPropertiesEnvelope GetProperties(string refValue)
    {
        _session.EnsureNotExpired();
        _session.TouchActivity();

        var (windowIndex, _) = RefFormat.Parse(refValue);
        var snapshotId = _session.GetCurrentSnapshotId(windowIndex);
        var node = _snapshotBuilder.ReadProperties(_session.RefTable.Resolve(refValue, snapshotId));
        return GetPropertiesEnvelope.From(node);
    }

    public object Click(string? refValue, int? pointX, int? pointY, string button, int clickCount, bool includeSnapshot, bool allowSelf = false, int? handle = null)
    {
        _session.EnsureNotExpired();
        CheckPointerHandle(handle, allowSelf, "click");
        ActionResult result;

        if (!string.IsNullOrEmpty(refValue))
        {
            var (windowIndex, _) = RefFormat.Parse(refValue);
            var snapshotId = _session.GetCurrentSnapshotId(windowIndex);
            var entry = _session.RefTable.Resolve(refValue, snapshotId);
            EnsureRefInWindow(refValue, entry.Hwnd, handle);
            GuardTarget(entry.Hwnd, allowSelf, "click");
            Indicate(entry, entry.Hwnd);
            result = Refusable(entry.Hwnd, () => _patternExecutor.Click(entry, button, clickCount));
        }
        else if (pointX.HasValue && pointY.HasValue)
        {
            SendToFocusedWindow(handle, h => _windowEnumerator.FocusWindow(h), NativeMethods.GetForegroundWindow,
                () => GuardTarget(WindowAt(pointX.Value, pointY.Value), allowSelf, "click"),
                () =>
                {
                    Indicate(pointX.Value, pointY.Value);
                    _inputSimulator.ClickAt(pointX.Value, pointY.Value, button, clickCount);
                });
            result = new ActionResult { Method = "SendInput" };
        }
        else
        {
            throw new ToolException(ErrorCodes.InvalidArgument, "Either ref or point is required.");
        }

        _session.TouchActivity();
        return BuildActionResponse(result.Method, refValue, includeSnapshot);
    }

    public object Drag(
        string? sourceRef,
        int? startX,
        int? startY,
        string? targetRef,
        int? endX,
        int? endY,
        string button,
        bool includeSnapshot,
        bool allowSelf = false,
        int? handle = null)
    {
        _session.EnsureNotExpired();
        CheckPointerHandle(handle, allowSelf, "drag");
        RefEntry? sourceEntry = null;
        RefEntry? targetEntry = null;

        if (!string.IsNullOrEmpty(sourceRef))
        {
            var (wIdx, _) = RefFormat.Parse(sourceRef);
            sourceEntry = _session.RefTable.Resolve(sourceRef, _session.GetCurrentSnapshotId(wIdx));
            EnsureRefInWindow(sourceRef, sourceEntry.Hwnd, handle);
        }

        if (!string.IsNullOrEmpty(targetRef))
        {
            var (wIdx, _) = RefFormat.Parse(targetRef);
            targetEntry = _session.RefTable.Resolve(targetRef, _session.GetCurrentSnapshotId(wIdx));
            EnsureRefInWindow(targetRef, targetEntry.Hwnd, handle);
        }

        var complete = (sourceEntry is not null || (startX.HasValue && startY.HasValue)) &&
                       (targetEntry is not null || (endX.HasValue && endY.HasValue));
        ActionResult result = null!;
        SendToFocusedWindow(complete ? handle : null, h => _windowEnumerator.FocusWindow(h), NativeMethods.GetForegroundWindow,
            () =>
            {
                if (sourceEntry is not null)
                    GuardTarget(sourceEntry.Hwnd, allowSelf, "drag");
                else if (startX.HasValue && startY.HasValue)
                    GuardTarget(WindowAt(startX.Value, startY.Value), allowSelf, "drag");
                if (targetEntry is not null)
                    GuardTarget(targetEntry.Hwnd, allowSelf, "drag");
                else if (endX.HasValue && endY.HasValue)
                    GuardTarget(WindowAt(endX.Value, endY.Value), allowSelf, "drag");
            },
            () =>
            {
                if (!HasPosition(sourceEntry) || !HasPosition(targetEntry))
                {
                    Indicate(null, (sourceEntry ?? targetEntry)!.Hwnd);
                }
                else if (complete)
                {
                    Indicate(() => new ActionMark(
                        sourceEntry is { Bbox: var box } ? new ScreenRect(box.X, box.Y, box.Width, box.Height) : null,
                        sourceEntry is null ? new ScreenPoint(startX!.Value, startY!.Value) : Center(sourceEntry.Bbox),
                        targetEntry is null ? new ScreenPoint(endX!.Value, endY!.Value) : Center(targetEntry.Bbox)));
                }
                result = _patternExecutor.Drag(sourceEntry, startX, startY, targetEntry, endX, endY, button);
            });
        _session.TouchActivity();
        return BuildActionResponse(result.Method, sourceRef ?? targetRef, includeSnapshot);
    }

    public object Scroll(
        string? refValue,
        int? pointX,
        int? pointY,
        string direction,
        int amount,
        bool includeSnapshot,
        bool allowSelf = false,
        int? handle = null)
    {
        _session.EnsureNotExpired();
        CheckPointerHandle(handle, allowSelf, "scroll");
        RefEntry? entry = null;

        if (!string.IsNullOrEmpty(refValue))
        {
            var (wIdx, _) = RefFormat.Parse(refValue);
            entry = _session.RefTable.Resolve(refValue, _session.GetCurrentSnapshotId(wIdx));
            EnsureRefInWindow(refValue, entry.Hwnd, handle);
        }

        var byPoint = entry is null && pointX.HasValue && pointY.HasValue;
        ActionResult result = null!;
        SendToFocusedWindow(byPoint ? handle : null, h => _windowEnumerator.FocusWindow(h), NativeMethods.GetForegroundWindow,
            () =>
            {
                if (entry is not null)
                    GuardTarget(entry.Hwnd, allowSelf, "scroll");
                else if (byPoint)
                    GuardTarget(WindowAt(pointX!.Value, pointY!.Value), allowSelf, "scroll");
            },
            () =>
            {
                if (entry is not null)
                    Indicate(entry, entry.Hwnd);
                else if (byPoint)
                    Indicate(pointX!.Value, pointY!.Value);
                result = Refusable(entry?.Hwnd ?? 0, () => _patternExecutor.Scroll(entry, pointX, pointY, direction, amount));
            });
        _session.TouchActivity();
        return BuildActionResponse(result.Method, refValue, includeSnapshot);
    }

    public object TypeText(string text, string? refValue, bool clearFirst, bool submit, bool includeSnapshot, string method = "auto", bool allowSelf = false, bool append = false, int? handle = null)
    {
        _session.EnsureNotExpired();
        RefEntry? entry = null;
        if (handle is not null)
            _windowEnumerator.ValidateHandle(handle.Value);

        if (!string.IsNullOrEmpty(refValue))
        {
            var (windowIndex, _) = RefFormat.Parse(refValue);
            var snapshotId = _session.GetCurrentSnapshotId(windowIndex);
            entry = _session.RefTable.Resolve(refValue, snapshotId);
        }

        if (entry is not null)
            EnsureRefInWindow(entry.Ref, entry.Hwnd, handle);

        // Without a ref or handle the text goes to the foreground window, so that is the target.
        var window = entry?.Hwnd ?? handle ?? NativeMethods.GetForegroundWindow();
        GuardTarget(window, allowSelf, "type_text");
        if (entry is null && handle is not null)
            _windowEnumerator.FocusWindow(window);

        var target = KeyboardTarget(window);
        Indicate(entry, window);
        var result = Refusable(window, () => _patternExecutor.TypeText(entry, text, clearFirst, submit, method, append, handle));
        _session.TouchActivity();
        return BuildActionResponse(result.Method, refValue, includeSnapshot,
            target: result.Method == "SendInput" ? target : null, submitted: result.Submitted);
    }

    public object SetValue(string refValue, string value, bool includeSnapshot, bool allowSelf = false)
    {
        _session.EnsureNotExpired();
        var (windowIndex, _) = RefFormat.Parse(refValue);
        var snapshotId = _session.GetCurrentSnapshotId(windowIndex);
        var entry = _session.RefTable.Resolve(refValue, snapshotId);
        GuardTarget(entry.Hwnd, allowSelf, "set_value");
        Indicate(entry, entry.Hwnd);
        Refusable(entry.Hwnd, () => _patternExecutor.SetValue(entry, value));
        _session.TouchActivity();
        return BuildActionResponse("ValuePattern", refValue, includeSnapshot, includeMethod: false);
    }

    public object Hotkey(string keys, int? handle, bool includeSnapshot, bool allowSelf = false)
    {
        return SendKeys("hotkey", keys, handle, 1, includeSnapshot, allowSelf);
    }

    public object PressKey(string key, int? handle, int count = 1, bool includeSnapshot = false, bool allowSelf = false)
    {
        return SendKeys("press_key", key, handle, count, includeSnapshot, allowSelf);
    }

    private object SendKeys(string tool, string keys, int? handle, int count, bool includeSnapshot, bool allowSelf)
    {
        _session.EnsureNotExpired();
        if (handle is not null)
        {
            _windowEnumerator.ValidateHandle(handle.Value);
            GuardTarget(handle.Value, allowSelf, tool);
            _windowEnumerator.FocusWindow(handle.Value);
        }

        object? target = null;
        SendToVerifiedWindow(Math.Max(1, count), handle, NativeMethods.GetForegroundWindow,
            window => GuardTarget(window, allowSelf, tool),
            window =>
            {
                target = KeyboardTarget(window);
                Indicate(null, window);
                _inputSimulator.SendHotkey(keys);
            });

        _session.TouchActivity();
        return BuildActionResponse("SendInput", null, includeSnapshot, target: target);
    }

    /// <summary>
    /// Sends <paramref name="count"/> times, checking the foreground window before each one: it must still be
    /// <paramref name="handle"/> when given, and must pass <paramref name="guard"/>. A failed check sends nothing more
    /// and reports how many were sent in <c>details.sentCount</c>, with <c>outcomeUnknown</c> when that is not 0.
    /// </summary>
    internal static void SendToVerifiedWindow(int count, nint? handle, Func<nint> foreground, Action<nint> guard, Action<nint> send)
    {
        InputSimulator.SendEach(count, sent =>
        {
            var window = foreground();
            if (handle is not null && window != handle.Value)
            {
                throw new ToolException(ErrorCodes.FocusFailed, "Another window took the foreground; no further keys were sent.",
                    new Dictionary<string, object?>
                    {
                        ["handle"] = (int)handle.Value,
                        ["sentCount"] = sent,
                        ["foregroundHwnd"] = (int)window,
                        ["foregroundTitle"] = window == 0 ? string.Empty : WindowEnumerator.GetWindowTitle(window)
                    });
            }

            try
            {
                guard(window);
            }
            catch (ToolException ex) when (ex.Error.Details is not null)
            {
                ex.Error.Details["sentCount"] = sent;
                throw;
            }

            send(window);
        });
    }

    /// <summary>The window that receives keyboard input, read before sending because the keys may close or rename it.</summary>
    private static object KeyboardTarget(nint window) =>
        new { handle = (int)window, title = window == 0 ? string.Empty : WindowEnumerator.GetWindowTitle(window) };

    public ScreenshotResponse Screenshot(int? handle, CaptureRegion? region, double scale)
    {
        _session.EnsureNotExpired();
        _session.TouchActivity();

        if (handle is 0)
            throw new ToolException(ErrorCodes.InvalidArgument, "handle must be a non-zero HWND integer.");

        UiaCall.SetTarget(handle ?? 0);
        var result = _windowCapture.Capture(handle, region, scale);
        return new ScreenshotResponse
        {
            ImageBase64 = result.ImageBase64,
            MimeType = result.MimeType,
            Width = result.Width,
            Height = result.Height,
            Origin = new ScreenPoint(result.OriginX, result.OriginY),
            Scale = result.Scale,
            WindowRect = result.WindowRect,
            CaptureMethod = result.CaptureMethod,
            Occluded = result.Occluded
        };
    }

    /// <summary>
    /// <see cref="Screenshot"/> with <c>outputPath</c>: writes the PNG inside <see cref="CaptureRoot"/> and returns the
    /// same metadata without the pixels. The path is checked before anything is captured.
    /// </summary>
    public ScreenshotFileResponse ScreenshotToFile(int? handle, CaptureRegion? region, double scale, string outputPath)
    {
        _session.EnsureNotExpired();
        _session.TouchActivity();

        var path = CapturePaths.ResolveToolOutput(outputPath, CaptureRoot);
        UiaCall.SetTarget(handle ?? 0);
        var result = _windowCapture.CaptureToFile(handle, region, scale, path);
        return new ScreenshotFileResponse
        {
            Path = result.Path,
            Bytes = result.Bytes,
            Sha256 = result.Sha256,
            MimeType = "image/png",
            Width = result.Width,
            Height = result.Height,
            Origin = new ScreenPoint(result.OriginX, result.OriginY),
            Scale = result.Scale,
            WindowRect = result.WindowRect,
            CaptureMethod = result.CaptureMethod,
            Occluded = result.Occluded
        };
    }

    public object Toggle(string refValue, bool includeSnapshot, bool allowSelf = false)
    {
        _session.EnsureNotExpired();
        var (windowIndex, _) = RefFormat.Parse(refValue);
        var snapshotId = _session.GetCurrentSnapshotId(windowIndex);
        var entry = _session.RefTable.Resolve(refValue, snapshotId);
        GuardTarget(entry.Hwnd, allowSelf, "toggle");
        Indicate(entry, entry.Hwnd);
        var result = Refusable(entry.Hwnd, () => _patternExecutor.Toggle(entry));
        _session.TouchActivity();
        return BuildActionResponse(result.Method, refValue, includeSnapshot);
    }

    public object Select(string refValue, bool includeSnapshot, bool allowSelf = false)
    {
        _session.EnsureNotExpired();
        var (windowIndex, _) = RefFormat.Parse(refValue);
        var snapshotId = _session.GetCurrentSnapshotId(windowIndex);
        var entry = _session.RefTable.Resolve(refValue, snapshotId);
        GuardTarget(entry.Hwnd, allowSelf, "select");
        Indicate(entry, entry.Hwnd);
        var result = Refusable(entry.Hwnd, () => _patternExecutor.Select(entry));
        _session.TouchActivity();
        return BuildActionResponse(result.Method, refValue, includeSnapshot);
    }

    public object Expand(string refValue, bool includeSnapshot, bool allowSelf = false)
    {
        _session.EnsureNotExpired();
        var (windowIndex, _) = RefFormat.Parse(refValue);
        var snapshotId = _session.GetCurrentSnapshotId(windowIndex);
        var entry = _session.RefTable.Resolve(refValue, snapshotId);
        GuardTarget(entry.Hwnd, allowSelf, "expand");
        Indicate(entry, entry.Hwnd);
        var result = Refusable(entry.Hwnd, () => _patternExecutor.Expand(entry));
        _session.TouchActivity();
        return BuildActionResponse(result.Method, refValue, includeSnapshot);
    }

    public object Collapse(string refValue, bool includeSnapshot, bool allowSelf = false)
    {
        _session.EnsureNotExpired();
        var (windowIndex, _) = RefFormat.Parse(refValue);
        var snapshotId = _session.GetCurrentSnapshotId(windowIndex);
        var entry = _session.RefTable.Resolve(refValue, snapshotId);
        GuardTarget(entry.Hwnd, allowSelf, "collapse");
        Indicate(entry, entry.Hwnd);
        var result = Refusable(entry.Hwnd, () => _patternExecutor.Collapse(entry));
        _session.TouchActivity();
        return BuildActionResponse(result.Method, refValue, includeSnapshot);
    }

    public object GetText(string refValue)
    {
        _session.EnsureNotExpired();
        var (windowIndex, _) = RefFormat.Parse(refValue);
        var snapshotId = _session.GetCurrentSnapshotId(windowIndex);
        var entry = _session.RefTable.Resolve(refValue, snapshotId);
        var text = Refusable(entry.Hwnd, () => _patternExecutor.GetText(entry));
        _session.TouchActivity();
        return new { ok = true, @ref = refValue, text };
    }

    public object InspectAt(int x, int y)
    {
        _session.EnsureNotExpired();
        _session.TouchActivity();
        UiaCall.SetTarget(WindowAt(x, y));
        var element = _snapshotBuilder.Automation.FromPoint(new System.Drawing.Point(x, y));
        if (element is null)
            throw new ToolException(ErrorCodes.ElementNotFound, $"No element found at point ({x}, {y}).");

        return new
        {
            ok = true,
            role = element.ControlType.ToString(),
            name = element.Name,
            automationId = element.AutomationId,
            className = element.ClassName,
            isEnabled = element.IsEnabled,
            isOffscreen = element.IsOffscreen
        };
    }

    public object WaitFor(int handle, string condition, string? target, int timeoutMs) =>
        WaitForAsync(handle, condition, target, timeoutMs).GetAwaiter().GetResult();

    public async Task<object> WaitForAsync(int handle, string condition, string? target, int timeoutMs,
        int settleMs = 200, long minBytes = 1, string? changedSinceUtc = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (timeoutMs < 0 || timeoutMs > 3600000 || settleMs < 0 || settleMs > 60000 || minBytes < 0)
            throw new ToolException(ErrorCodes.InvalidArgument, "Invalid timeout, quiet duration, or minimum file size.");
        DateTimeOffset? changedSince = null;
        if (changedSinceUtc is not null)
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(changedSinceUtc, @"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d{1,7})?(?:Z|[+-]\d{2}:\d{2})$") ||
                !DateTimeOffset.TryParse(changedSinceUtc, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal, out var timestamp))
                throw new ToolException(ErrorCodes.InvalidArgument, "changedSinceUtc must be an ISO timestamp.");
            changedSince = timestamp;
        }
        string[] known = ["process-exists", "file-exists", "file-stable", "window-active", "window-closed", "element-exists", "element-enabled", "text-visible", "element-gone", "element-hidden", "value-equals"];
        if (!known.Contains(condition)) throw new ToolException(ErrorCodes.InvalidArgument, $"Unknown condition: {condition}");
        var osLevel = OsWaitConditions.IsOsLevelCondition(condition);
        if (!osLevel) await Dispatcher.InvokeAsync(() => { _session.EnsureNotExpired(); _windowEnumerator.ValidateHandle(handle); return true; }, cancellationToken);
        else if (string.IsNullOrWhiteSpace(target))
            throw new ToolException(ErrorCodes.InvalidArgument, "target is required for OS-level waits.");
        var readiness = new FileReadiness();
        var stopwatch = Stopwatch.StartNew();
        var delayMs = 50;
        var gone = new GoneSearch();
        while (stopwatch.ElapsedMilliseconds <= timeoutMs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (osLevel)
            {
                var ready = condition == "file-stable"
                    ? readiness.Observe(target!, settleMs, minBytes, changedSince)
                    : OsWaitConditions.TryEvaluate(condition, target, out _);
                if (ready) return new { ok = true, condition, target, elapsedMs = (int)stopwatch.ElapsedMilliseconds };
            }
            else
            {
                if (condition is "element-gone" or "element-hidden" && !NativeMethods.IsWindow(handle))
                    return new { ok = true, condition, target, elapsedMs = (int)stopwatch.ElapsedMilliseconds };
                if (condition != "window-closed" && !NativeMethods.IsWindow(handle))
                    throw new ToolException(ErrorCodes.WindowGone, "Window closed while waiting.");
                try
                {
                    var outcome = await Dispatcher.InvokeAsync(() => EvaluateWaitCondition(handle, condition, target, gone), cancellationToken);
                    if (outcome is not null)
                    {
                        if (RefFormat.IsValid(outcome.Value.Ref)) return new { ok = true, outcome.Value.Ref, elapsedMs = (int)stopwatch.ElapsedMilliseconds };
                        return new { ok = true, condition, target, elapsedMs = (int)stopwatch.ElapsedMilliseconds };
                    }
                }
                catch (ToolException ex) when (ex.Error.Code == ErrorCodes.ElementNotFound) { }
            }
            var remaining = timeoutMs - (int)stopwatch.ElapsedMilliseconds;
            if (remaining <= 0) break;
            await Task.Delay(Math.Min(delayMs, remaining), cancellationToken);
            delayMs = Math.Min(delayMs * 2, 500);
        }
        var still = gone.StillThere is null ? "" : $" Still on screen: \"{gone.StillThere}\".";
        throw new ToolException(ErrorCodes.Timeout, $"wait_for timed out after {timeoutMs} ms.{still}", osLevel ? null : RelatedWindows.Explain(handle));
    }

    /// <summary>What one wait for an element to disappear has learned so far.</summary>
    private sealed class GoneSearch
    {
        /// <summary>An element with exactly the target name was seen, so from then on names that only contain it do not count.</summary>
        public bool SeenExactly;

        /// <summary>The element that the last search still found.</summary>
        public string? StillThere;
    }

    private (string Ref, string Role, string? Name)? EvaluateWaitCondition(int handle, string condition, string? target, GoneSearch gone)
    {
        UiaCall.SetTarget(handle);
        return condition switch
        {
            "window-active" when NativeMethods.GetForegroundWindow() == (nint)handle => ("active", "Window", "active"),
            "window-closed" when !NativeMethods.IsWindow(handle) => ("closed", "Window", "closed"),
            "window-active" or "window-closed" => null, // not yet: keep polling until timeout
            "element-exists" => FindForWait(handle, target, requireEnabled: false, requireVisible: false),
            "element-enabled" => FindForWait(handle, target, requireEnabled: true, requireVisible: false),
            "text-visible" => FindForWait(handle, target, requireEnabled: false, requireVisible: true),
            "element-gone" or "element-hidden" => FindGoneForWait(handle, target, gone),
            "value-equals" => FindValueEqualsForWait(handle, target),
            _ => throw new ToolException(ErrorCodes.InvalidArgument, $"Unknown condition: {condition}")
        };
    }

    private (string Ref, string Role, string? Name)? FindForWait(int handle, string? target, bool requireEnabled, bool requireVisible)
    {
        if (string.IsNullOrWhiteSpace(target))
            throw new ToolException(ErrorCodes.InvalidArgument, "target is required for this condition.");

        var windowIndex = _session.TryGetWindowIndex(handle);
        var snapshotId = windowIndex.HasValue ? _session.GetCurrentSnapshotId(windowIndex.Value) : null;

        // 2. Targeted live UIA search without full snapshot rebuild
        FlaUI.Core.AutomationElements.AutomationElement? root;
        try
        {
            root = _snapshotBuilder.Automation.FromHandle((nint)handle);
            if (root is null) return null;
        }
        catch
        {
            return null;
        }

        var cf = _snapshotBuilder.Automation.ConditionFactory;
        var match = root.FindFirstDescendant(cf.ByName(target).Or(cf.ByAutomationId(target)));
        if (match is null)
        {
            match = root.FindAllDescendants().FirstOrDefault(e => MatchesPartly(e, target));
        }

        if (match is null)
            return null;

        if (requireEnabled && !match.IsEnabled)
            return null;

        if (requireVisible && match.IsOffscreen)
            return null;

        // Take a single snapshot only upon successful match to assign fresh valid refs
        var envelope = Snapshot(handle, "window", "control", includeOffscreen: true);
        var registeredWinIdx = _session.TryGetWindowIndex(handle)!;
        var snapGuid = Guid.Parse(envelope.SnapshotId);
        try
        {
            var freshEntry = _session.RefTable.FindElement(registeredWinIdx.Value, snapGuid, "name", target, "contains", 0);
            return (freshEntry.Ref, freshEntry.Node.Role, freshEntry.Node.Name);
        }
        catch
        {
            var node = _snapshotBuilder.RegisterElement(_session, handle, match);
            return (node.Ref, node.Role, node.Name);
        }
    }

    /// <summary>The fallback of element waits when no element has exactly the target as its name or AutomationId.</summary>
    private static bool MatchesPartly(AutomationElement element, string target) =>
        SafeProbe(() => element.Name?.Contains(target, StringComparison.OrdinalIgnoreCase) == true) ||
        SafeProbe(() => element.AutomationId?.Contains(target, StringComparison.OrdinalIgnoreCase) == true);

    /// <summary>Null, so the wait goes on, unless a search that ran to its end found no matching element on screen.</summary>
    private (string Ref, string Role, string? Name)? FindGoneForWait(int handle, string? target, GoneSearch gone)
    {
        if (string.IsNullOrWhiteSpace(target))
            throw new ToolException(ErrorCodes.InvalidArgument, "target is required for this condition.");

        gone.StillThere = null;
        try
        {
            var root = _snapshotBuilder.Automation.FromHandle((nint)handle);
            if (root is not null)
            {
                var cf = _snapshotBuilder.Automation.ConditionFactory;
                var matches = root.FindAllDescendants(cf.ByName(target).Or(cf.ByAutomationId(target)));
                gone.SeenExactly |= matches.Length > 0;
                if (!gone.SeenExactly)
                    matches = [.. root.FindAllDescendants().Where(e => Exists(() => MatchesPartly(e, target)))];

                var left = matches.FirstOrDefault(e => Exists(() => !SafeProbe(() => e.IsOffscreen)));
                if (left is null)
                    return ("gone", "Element", target);
                Exists(() => { gone.StillThere = left.Name; return true; });
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The window hangs or closed halfway through. Only a closed one proves anything, and the wait checks for that.
        }

        return null;
    }

    /// <summary>False when the element vanished before <paramref name="probe"/> could read it.</summary>
    private static bool Exists(Func<bool> probe)
    {
        try
        {
            return probe();
        }
        catch (System.Runtime.InteropServices.COMException ex) when ((uint)ex.HResult == FlaUI.Core.Tools.Com.UIA_E_ELEMENTNOTAVAILABLE)
        {
            return false;
        }
    }

    private (string Ref, string Role, string? Name)? FindValueEqualsForWait(int handle, string? target)
    {
        if (string.IsNullOrWhiteSpace(target))
            throw new ToolException(ErrorCodes.InvalidArgument, "target is required for this condition.");

        FlaUI.Core.AutomationElements.AutomationElement? root;
        try
        {
            root = _snapshotBuilder.Automation.FromHandle((nint)handle);
            if (root is null) return null;
        }
        catch
        {
            return null;
        }

        var match = root.FindAllDescendants().FirstOrDefault(e =>
            SafeProbe(() => e.Patterns.Value.IsSupported && e.Patterns.Value.Pattern.Value.Value == target) ||
            SafeProbe(() => e.Name == target));

        if (match is not null)
        {
            var node = _snapshotBuilder.RegisterElement(_session, handle, match);
            return (node.Ref, node.Role, node.Name);
        }

        return null;
    }

    private static bool SafeProbe(Func<bool> probe)
    {
        UiaCall.ThrowIfAbandoned();
        try
        {
            return probe();
        }
        catch (FlaUI.Core.Exceptions.PropertyNotSupportedException)
        {
            return false;
        }
        catch (FlaUI.Core.Exceptions.PatternNotSupportedException)
        {
            return false;
        }
    }

    private object BuildActionResponse(string method, string? refValue, bool includeSnapshot, bool includeMethod = true,
        object? target = null, bool? submitted = null)
    {
        var response = new Dictionary<string, object?> { ["ok"] = true };
        if (includeMethod)
            response["method"] = method;
        if (submitted is not null)
            response["submitted"] = submitted;
        if (target is not null)
            response["target"] = target;

        if (!includeSnapshot || string.IsNullOrEmpty(refValue))
            return response;

        try
        {
            var (windowIndex, _) = RefFormat.Parse(refValue);
            var handle = (int)_session.GetHandle(windowIndex);
            response["snapshotDelta"] = Snapshot(handle, "window", "control", includeOffscreen: false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Without this the error would look like one from before the action, and a retry would act twice.
            var error = (ex as ToolException)?.Error
                ?? ToolError.Create(ex is TimeoutException ? ErrorCodes.Timeout : ErrorCodes.InternalError, ex.Message);
            throw new ToolException(error.Code, $"The action was carried out, but the snapshot after it failed: {error.Message}",
                new Dictionary<string, object?>(error.Details ?? []) { ["outcomeUnknown"] = true });
        }
        return response;
    }
}
