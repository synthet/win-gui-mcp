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

    /// <summary>ADR-0005: every tool that changes an app or the desktop is refused.</summary>
    public bool ReadOnly { get; init; }

    /// <summary>The first line of each tool that writes, so that a refusal does not depend on the other arguments.</summary>
    private void RefuseWhenReadOnly(string tool)
    {
        if (ReadOnly)
            throw ReadOnlyMode.Refused(tool);
    }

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
        IActionIndicator? indicator = null,
        WinGuiCoreOptions? options = null)
    {
        ReadOnly = options?.ReadOnly ?? ReadOnlyMode.FromEnvironment();
        _session = session;
        _windowEnumerator = windowEnumerator;
        Focus = h => _windowEnumerator.FocusWindow(h);
        _snapshotBuilder = snapshotBuilder;
        _patternExecutor = patternExecutor;
        _patternExecutor.FocusedElement ??= () => _snapshotBuilder.Automation.FocusedElement();
        _inputSimulator = inputSimulator;
        _windowCapture = windowCapture;
        Look = _windowCapture.Look;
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
        CheckProtection(target, allowSelf, tool);
        _checkTarget?.Invoke(target);
    }

    /// <summary>
    /// As <see cref="GuardTarget"/>, and also for the window that the element is really in: a snapshot can hold elements of
    /// another window, which its own window owns or contains.
    /// </summary>
    private void GuardRef(RefEntry entry, bool allowSelf, string tool)
    {
        GuardTarget(entry.Hwnd, allowSelf, tool);
        var protects = !allowSelf && _protectedWindows.Any;
        if (!protects && _checkTarget is null)
            return; // the question goes to the application
        var window = _patternExecutor.HandleOf(entry.Element);
        if (protects)
            CheckProtection(window, allowSelf, tool);
        if (window != 0) // 0: the application does not tell
            _checkTarget?.Invoke(window);
    }

    /// <summary>
    /// For the mouse and the keys that an action may need: they reach the window under the pointer or with the keyboard focus,
    /// which can be another one inside the target.
    /// </summary>
    /// <param name="alsoCheck">Another check of the caller, after these.</param>
    private T WithInputGuard<T>(bool allowSelf, string tool, Func<T> action, System.Action? alsoCheck = null) =>
        alsoCheck is null && _checkTarget is null && (allowSelf || !_protectedWindows.Any) ? action() : InputSimulator.WithCheck(window =>
        {
            CheckReceiver(window, allowSelf, tool);
            alsoCheck?.Invoke();
        }, action);

    private void CheckReceiver(nint window, bool allowSelf, string tool)
    {
        CheckProtection(window, allowSelf, tool);
        _checkTarget?.Invoke(window);
    }

    private void CheckProtection(nint window, bool allowSelf, string tool)
    {
        _protectedWindows.Check(window, allowSelf, tool);
        // The open list of a box is a window of its own, which nobody protects.
        if (ClassicControl.BoxOf(window) is not 0 and var box)
            _protectedWindows.Check(box, allowSelf, tool);
    }

    [ThreadStatic] private static Action<nint>? _checkTarget;
    [ThreadStatic] private static bool _inScenario;

    /// <summary>
    /// Runs a tool that must also pass <paramref name="check"/> for every window it is about to act on, looked up right
    /// before the action. Only for this call: another one runs without it.
    /// </summary>
    /// <param name="scenarioStep">Its points and screenshots have nothing to do with what the agent has seen.</param>
    internal static T WithTargetCheck<T>(Action<nint>? check, Func<T> action, bool scenarioStep = false)
    {
        var (previous, wasInScenario) = (_checkTarget, _inScenario);
        (_checkTarget, _inScenario) = (check, scenarioStep);
        try { return action(); }
        finally { (_checkTarget, _inScenario) = (previous, wasInScenario); }
    }

    // Replaced by tests, which have no window.
    internal Func<nint, ScreenRect?> WindowArea { get; init; } = VisibleArea;

    internal Func<nint> Foreground { get; init; } = NativeMethods.GetForegroundWindow;

    internal Func<int, int, nint> WindowUnder { get; init; } = WindowAt;
    internal Action<nint> Focus { get; init; }
    internal Action<int> Pause { get; init; } = Thread.Sleep;

    internal Func<nint, CaptureRegion?, FrameLook> Look { get; init; }

    internal ActionEffects Effects { get; init; } = new();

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

    /// <summary>
    /// Guards the exact window at a point, which may be a protected child, and returns its top-level window. Looked up
    /// before the input, because that may destroy the control under the point.
    /// </summary>
    private nint GuardPoint(int x, int y, bool allowSelf, string tool)
    {
        var hit = WindowUnder(x, y);
        GuardTarget(hit, allowSelf, tool);
        var root = NativeMethods.GetAncestor(hit, NativeMethods.GA_ROOT);
        return root != 0 ? root : hit;
    }

    /// <summary>
    /// Checks the point right before mouse input and returns the top-level window that will get it. Runs after the focus
    /// change, which can change the order of the windows. The order may still be settling then, so it tries again for a short
    /// time. Each try makes every check, because another window, also a protected one, can come to the point in between.
    /// </summary>
    /// <param name="handle">The point must be in this window or in one of its popups, because another window would get the input.</param>
    /// <param name="alsoCheck">Another check of the caller that is more important than an outdated screenshot.</param>
    private nint CheckPoint(int? handle, int x, int y, bool allowSelf, string tool, System.Action? alsoCheck = null)
    {
        var wanted = TopLevelOf(handle);
        for (var waited = 0; ; waited += PointRetryMs)
        {
            var last = waited >= PointWaitMs;
            nint top = 0;
            if (wanted is null || IsInWindow(wanted.Value, x, y, out top))
            {
                var hit = GuardPoint(x, y, allowSelf, tool);
                alsoCheck?.Invoke();
                if (Outdated(x, y, hit, wanted) is not { } outdated)
                    return hit;
                if (last)
                    throw OutdatedError(outdated, x, y);
            }
            else if (last)
            {
                GuardPoint(x, y, allowSelf, tool); // a window that may not be touched at all is the more important answer
                throw NotInWindow(top, wanted.Value, x, y);
            }
            Pause(PointRetryMs);
        }
    }

    private static nint? TopLevelOf(int? handle) =>
        handle is null ? null : NativeMethods.GetAncestor(handle.Value, NativeMethods.GA_ROOT) is var root and not 0 ? root : handle.Value;

    private const int PointRetryMs = 50;
    private const int PointWaitMs = 200;

    private bool IsInWindow(nint window, int x, int y, out nint top)
    {
        top = _patternExecutor.TopWindowAt(x, y);
        return top != 0 && (top == window || RelatedWindows.IsPopupOf(top, window));
    }

    /// <summary>ADR-0004. The points in a scenario come from its file and not from a screenshot that the agent looked at.</summary>
    private OutdatedPoint? Outdated(int x, int y, nint hit, nint? wanted) =>
        _inScenario || _patternExecutor.TopWindowAt(x, y) == 0 ? null : _session.Views.Check(x, y, hit, wanted);

    private static ToolException OutdatedError(OutdatedPoint outdated, int x, int y)
    {
        var details = new Dictionary<string, object?> { ["stale"] = true, ["reason"] = outdated.Reason, ["handle"] = (int)outdated.Window };
        if (outdated.Seen is not null)
        {
            details["seenRect"] = outdated.Seen;
            details["currentRect"] = outdated.Current;
        }
        return new ToolException(ErrorCodes.VisibilityMismatch, outdated.Reason switch
        {
            "moved" => $"Window {outdated.Window} has moved or changed its size since the screenshot that showed this point, so no mouse input was sent. Take a new screenshot and read the position again.",
            "closed" => $"The window that the screenshot showed at ({x}, {y}) is closed or hidden, so no mouse input was sent. Take a new screenshot.",
            _ => $"{Described(outdated.Window)} is at ({x}, {y}), but the last screenshot of this point showed another window, so no mouse input was sent. Pass the handle of the window you mean, or take a new screenshot that shows this one."
        }, RelatedWindows.Explain(outdated.Window, details));
    }

    private static string Described(nint window)
    {
        NativeMethods.GetWindowThreadProcessId(window, out var pid);
        return $"Window {window} '{WindowEnumerator.GetWindowTitle(window)}' ({WindowEnumerator.GetProcessName((int)pid)})";
    }

    private static ToolException NotInWindow(nint top, nint window, int x, int y) =>
        new(ErrorCodes.VisibilityMismatch,
            top == 0
                ? $"No window is at ({x}, {y}), so this mouse input was not sent."
                : $"{Described(top)} is at ({x}, {y}), not window {window}, so this mouse input was not sent. If you mean that window, pass its handle.",
            RelatedWindows.Explain(window));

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
        RefuseWhenReadOnly("launch_app");
        _session.EnsureNotExpired();
        var result = _windowEnumerator.LaunchApp(path, appUserModelId, args, waitForWindowMs, _protectedWindows.IsProtected);
        return new { ok = true, handle = result.Handle, title = result.Title, pid = result.Pid, isNew = result.IsNew };
    }

    public object FocusWindow(int handle)
    {
        RefuseWhenReadOnly("focus_window");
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
        RefuseWhenReadOnly("close_window");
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
    /// refuses. Not after a UIA timeout, when the application hangs and may still carry out the first call, and not after any
    /// other error: it may have carried it out, and a second request could reach the question whether to save.
    /// </summary>
    internal static string CloseWith(nint handle, Func<AutomationElement?> attach, System.Action postClose, Func<nint, bool>? isOpen = null)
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
            catch (Exception ex) when (UiaCall.MayGoOnAfter(ex))
            {
                if (!PatternExecutor.IsRefusal(ex))
                {
                    isOpen ??= NativeMethods.IsWindow;
                    if (SpinWait.SpinUntil(() => !isOpen(handle), TimeSpan.FromMilliseconds(500)))
                        return "WindowPattern";
                    throw PatternExecutor.MayHaveActed(handle, ex);
                }
            }
        }

        UiaCall.ThrowIfAbandoned();
        postClose();
        return "WM_CLOSE";
    }

    public object SetWindowState(int handle, string state, int? x = null, int? y = null, int? width = null, int? height = null, bool allowSelf = false)
    {
        RefuseWhenReadOnly("set_window_state");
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

    /// <summary>
    /// How deep a tree can be in a result. JSON readers and writers stop at 64 levels by default, the SDK's too; each level
    /// of the tree takes 2, and a scenario that saves the result of an action needs up to 10 around it and in the last element.
    /// </summary>
    internal const int MaxReturnedDepth = 27;

    /// <summary>How long a name or a value can be in a tree and in the result of <see cref="FindElement"/> (ADR-0007).</summary>
    internal const int MaxReturnedField = 1_000;

    /// <summary>
    /// For a result: a deeper tree is cut at <see cref="MaxReturnedDepth"/> and marked there, and so are names and values above
    /// <see cref="MaxReturnedField"/>. The refs below and the whole texts are kept, so <see cref="FindElement"/> still finds them.
    /// </summary>
    public SnapshotEnvelope Snapshot(
        int handle,
        string scope,
        string detail,
        bool includeOffscreen,
        string? rootRef = null,
        int maxDepth = 32)
    {
        var whole = WholeSnapshot(handle, scope, detail, includeOffscreen, rootRef, maxDepth);
        return whole.With(whole.Tree.CutAt(MaxReturnedDepth).Shorten(MaxReturnedField, MaxReturnedField));
    }

    private SnapshotEnvelope WholeSnapshot(int handle, string scope, string detail, bool includeOffscreen, string? rootRef = null, int maxDepth = 32)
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
        if (windowIndex is null || _session.GetCurrentSnapshotId(windowIndex.Value) is not { } current || !_session.RefTable.HasSnapshot(current))
            WholeSnapshot(handle, "window", "control", includeOffscreen: false);

        var registeredIndex = _session.RegisterWindow(handle);
        var snapshotId = _session.GetCurrentSnapshotId(registeredIndex)
            ?? throw new ToolException(ErrorCodes.WindowGone, "The window closed during the search.");

        var entry = _session.RefTable.FindElement(registeredIndex, snapshotId, by, value, match, nth, out var matchCount);
        var name = entry.Node.Name;
        if (name is null || name.Length <= MaxReturnedField)
            return new { ok = true, entry.Ref, role = entry.Node.Role, name, matchCount };
        return new
        {
            ok = true,
            entry.Ref,
            role = entry.Node.Role,
            name = name[..TextPart.Of(name, 0, MaxReturnedField).End],
            fullLength = new { name = name.Length },
            matchCount
        };
    }

    public GetPropertiesEnvelope GetProperties(string refValue)
    {
        _session.EnsureNotExpired();
        _session.TouchActivity();

        var (windowIndex, _) = RefFormat.Parse(refValue);
        var snapshotId = _session.GetCurrentSnapshotId(windowIndex);
        var node = _snapshotBuilder.ReadProperties(_session.RefTable.Resolve(refValue, snapshotId));
        // The name stays whole: get_text gives a text or a value first, so this is the only way to read a long name.
        return GetPropertiesEnvelope.From(node.Shorten(int.MaxValue, TextPart.DefaultLimit));
    }

    public object Click(string? refValue, int? pointX, int? pointY, string button, int clickCount, bool includeSnapshot, bool allowSelf = false, int? handle = null)
    {
        RefuseWhenReadOnly("click");
        _session.EnsureNotExpired();
        var before = Effects.Start();
        CheckPointerHandle(handle, allowSelf, "click");
        ActionResult result = null!;
        nint window = 0;

        if (!string.IsNullOrEmpty(refValue))
        {
            var (windowIndex, _) = RefFormat.Parse(refValue);
            var snapshotId = _session.GetCurrentSnapshotId(windowIndex);
            var entry = _session.RefTable.Resolve(refValue, snapshotId);
            EnsureRefInWindow(refValue, entry.Hwnd, handle);
            GuardRef(entry, allowSelf, "click");
            Indicate(entry, entry.Hwnd);
            result = Refusable(entry.Hwnd, () => WithInputGuard(allowSelf, "click", () => _patternExecutor.Click(entry, button, clickCount)));
            window = entry.Hwnd;
        }
        else if (pointX.HasValue && pointY.HasValue)
        {
            SendToFocusedWindow(handle, Focus, Foreground,
                () => window = CheckPoint(handle, pointX.Value, pointY.Value, allowSelf, "click"),
                () =>
                {
                    Indicate(pointX.Value, pointY.Value);
                    var wanted = TopLevelOf(handle); // a click may close it
                    result = WithInputGuard(allowSelf, "click", () =>
                    {
                        _inputSimulator.ClickAt(pointX.Value, pointY.Value, button, clickCount);
                        return new ActionResult { Method = "SendInput" };
                    }, wanted is null ? null : () =>
                    {
                        if (!IsInWindow(wanted.Value, pointX.Value, pointY.Value, out var top))
                            throw NotInWindow(top, wanted.Value, pointX.Value, pointY.Value);
                    });
                });
            window = handle ?? window;
        }
        else
        {
            throw new ToolException(ErrorCodes.InvalidArgument, "Either ref or point is required.");
        }

        _session.TouchActivity();
        return BuildActionResponse(before, result.Method, window, includeSnapshot);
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
        RefuseWhenReadOnly("drag");
        _session.EnsureNotExpired();
        var before = Effects.Start();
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
        nint under = 0;
        ActionResult result = null!;
        SendToFocusedWindow(complete ? handle : null, Focus, Foreground,
            () =>
            {
                if (sourceEntry is null && complete)
                {
                    under = CheckPoint(handle, startX!.Value, startY!.Value, allowSelf, "drag", GuardEnd); // not the end: a drag may lead out of the window
                    return;
                }
                if (sourceEntry is not null)
                    GuardRef(sourceEntry, allowSelf, "drag");
                else if (startX.HasValue && startY.HasValue)
                    under = GuardPoint(startX.Value, startY.Value, allowSelf, "drag");
                GuardEnd();

                void GuardEnd()
                {
                    if (targetEntry is not null)
                        GuardRef(targetEntry, allowSelf, "drag");
                    else if (endX.HasValue && endY.HasValue)
                        GuardPoint(endX.Value, endY.Value, allowSelf, "drag");
                }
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
                result = WithInputGuard(allowSelf, "drag", () => _patternExecutor.Drag(sourceEntry, startX, startY, targetEntry, endX, endY, button));
            });
        _session.TouchActivity();
        return BuildActionResponse(before, result.Method, sourceEntry?.Hwnd ?? targetEntry?.Hwnd ?? handle ?? under, includeSnapshot,
            pressed: sourceEntry?.Hwnd ?? handle ?? under);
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
        RefuseWhenReadOnly("scroll");
        _session.EnsureNotExpired();
        var before = Effects.Start();
        CheckPointerHandle(handle, allowSelf, "scroll");
        RefEntry? entry = null;

        if (!string.IsNullOrEmpty(refValue))
        {
            var (wIdx, _) = RefFormat.Parse(refValue);
            entry = _session.RefTable.Resolve(refValue, _session.GetCurrentSnapshotId(wIdx));
            EnsureRefInWindow(refValue, entry.Hwnd, handle);
        }

        var byPoint = entry is null && pointX.HasValue && pointY.HasValue;
        nint under = 0;
        ActionResult result = null!;
        SendToFocusedWindow(byPoint ? handle : null, Focus, Foreground,
            () =>
            {
                if (entry is not null)
                    GuardRef(entry, allowSelf, "scroll");
                else if (byPoint)
                    under = CheckPoint(handle, pointX!.Value, pointY!.Value, allowSelf, "scroll");
            },
            () =>
            {
                if (entry is not null)
                    Indicate(entry, entry.Hwnd);
                else if (byPoint)
                    Indicate(pointX!.Value, pointY!.Value);
                result = Refusable(entry?.Hwnd ?? 0, () => WithInputGuard(allowSelf, "scroll", () => _patternExecutor.Scroll(entry, pointX, pointY, direction, amount)));
            });
        _session.TouchActivity();
        return BuildActionResponse(before, result.Method, entry?.Hwnd ?? handle ?? under, includeSnapshot);
    }

    public object TypeText(string text, string? refValue, bool clearFirst, bool submit, bool includeSnapshot, string method = "auto", bool allowSelf = false, bool append = false, int? handle = null)
    {
        RefuseWhenReadOnly("type_text");
        _session.EnsureNotExpired();
        var before = Effects.Start();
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
        var window = entry?.Hwnd ?? handle ?? Foreground();
        if (entry is not null)
            GuardRef(entry, allowSelf, "type_text");
        else
            GuardTarget(window, allowSelf, "type_text");
        if (entry is null && handle is not null)
            _windowEnumerator.FocusWindow(window);

        var target = KeyboardTarget(window);
        Indicate(entry, window);
        var result = Refusable(window, () => WithInputGuard(allowSelf, "type_text",
            () => _patternExecutor.TypeText(entry, text, clearFirst, submit, method, append, window)));
        _session.TouchActivity();
        return BuildActionResponse(before, result.Method, window, includeSnapshot,
            target: result.Method == "SendInput" ? target : null, submitted: result.Submitted, verified: result.Verified);
    }

    public object SetValue(string refValue, string value, bool includeSnapshot, bool allowSelf = false)
    {
        RefuseWhenReadOnly("set_value");
        _session.EnsureNotExpired();
        var before = Effects.Start();
        var (windowIndex, _) = RefFormat.Parse(refValue);
        var snapshotId = _session.GetCurrentSnapshotId(windowIndex);
        var entry = _session.RefTable.Resolve(refValue, snapshotId);
        GuardRef(entry, allowSelf, "set_value");
        Indicate(entry, entry.Hwnd);
        Refusable(entry.Hwnd, () => _patternExecutor.SetValue(entry, value));
        _session.TouchActivity();
        return BuildActionResponse(before, "ValuePattern", entry.Hwnd, includeSnapshot, includeMethod: false);
    }

    public object Hotkey(string keys, int? handle, bool includeSnapshot, bool allowSelf = false)
    {
        RefuseWhenReadOnly("hotkey");
        return SendKeys("hotkey", keys, handle, 1, includeSnapshot, allowSelf);
    }

    public object PressKey(string key, int? handle, int count = 1, bool includeSnapshot = false, bool allowSelf = false)
    {
        RefuseWhenReadOnly("press_key");
        return SendKeys("press_key", key, handle, count, includeSnapshot, allowSelf);
    }

    private object SendKeys(string tool, string keys, int? handle, int count, bool includeSnapshot, bool allowSelf)
    {
        _session.EnsureNotExpired();
        var before = Effects.Start();
        if (handle is not null)
        {
            _windowEnumerator.ValidateHandle(handle.Value);
            GuardTarget(handle.Value, allowSelf, tool);
            _windowEnumerator.FocusWindow(handle.Value);
        }

        object? target = null;
        nint receiver = 0;
        SendToVerifiedWindow(Math.Max(1, count), handle, Foreground,
            window =>
            {
                GuardTarget(window, allowSelf, tool);
                CheckReceiver(_inputSimulator.KeyReceiver(), allowSelf, tool); // can be another window inside it
            },
            window =>
            {
                receiver = window;
                target = KeyboardTarget(window);
                Indicate(null, window);
                _inputSimulator.SendHotkey(keys);
            });

        _session.TouchActivity();
        return BuildActionResponse(before, "SendInput", receiver, includeSnapshot, target: target);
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

    private void Remember(ScreenView? view)
    {
        if (view is not null && !_inScenario)
            _session.Views.Add(view);
    }

    public ScreenshotResponse Screenshot(int? handle, CaptureRegion? region, double scale)
    {
        _session.EnsureNotExpired();
        _session.TouchActivity();

        if (handle is 0)
            throw new ToolException(ErrorCodes.InvalidArgument, "handle must be a non-zero HWND integer.");

        UiaCall.SetTarget(handle ?? 0);
        var result = _windowCapture.Capture(handle, region, scale);
        Remember(result.View);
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
            Occluded = result.Occluded,
            FrameHash = result.FrameHash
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
        Remember(result.View);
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
            Occluded = result.Occluded,
            FrameHash = result.FrameHash
        };
    }

    public object Toggle(string refValue, bool includeSnapshot, bool allowSelf = false)
    {
        RefuseWhenReadOnly("toggle");
        _session.EnsureNotExpired();
        var before = Effects.Start();
        var (windowIndex, _) = RefFormat.Parse(refValue);
        var snapshotId = _session.GetCurrentSnapshotId(windowIndex);
        var entry = _session.RefTable.Resolve(refValue, snapshotId);
        GuardRef(entry, allowSelf, "toggle");
        Indicate(entry, entry.Hwnd);
        var result = Refusable(entry.Hwnd, () => _patternExecutor.Toggle(entry));
        _session.TouchActivity();
        return BuildActionResponse(before, result.Method, entry.Hwnd, includeSnapshot);
    }

    public object Select(string refValue, bool includeSnapshot, bool allowSelf = false)
    {
        RefuseWhenReadOnly("select");
        _session.EnsureNotExpired();
        var before = Effects.Start();
        var (windowIndex, _) = RefFormat.Parse(refValue);
        var snapshotId = _session.GetCurrentSnapshotId(windowIndex);
        var entry = _session.RefTable.Resolve(refValue, snapshotId);
        GuardRef(entry, allowSelf, "select");
        Indicate(entry, entry.Hwnd);
        var result = Refusable(entry.Hwnd, () => _patternExecutor.Select(entry));
        _session.TouchActivity();
        return BuildActionResponse(before, result.Method, entry.Hwnd, includeSnapshot);
    }

    public object Expand(string refValue, bool includeSnapshot, bool allowSelf = false)
    {
        RefuseWhenReadOnly("expand");
        _session.EnsureNotExpired();
        var before = Effects.Start();
        var (windowIndex, _) = RefFormat.Parse(refValue);
        var snapshotId = _session.GetCurrentSnapshotId(windowIndex);
        var entry = _session.RefTable.Resolve(refValue, snapshotId);
        GuardRef(entry, allowSelf, "expand");
        Indicate(entry, entry.Hwnd);
        var result = Refusable(entry.Hwnd, () => _patternExecutor.Expand(entry));
        _session.TouchActivity();
        return BuildActionResponse(before, result.Method, entry.Hwnd, includeSnapshot);
    }

    public object Collapse(string refValue, bool includeSnapshot, bool allowSelf = false)
    {
        RefuseWhenReadOnly("collapse");
        _session.EnsureNotExpired();
        var before = Effects.Start();
        var (windowIndex, _) = RefFormat.Parse(refValue);
        var snapshotId = _session.GetCurrentSnapshotId(windowIndex);
        var entry = _session.RefTable.Resolve(refValue, snapshotId);
        GuardRef(entry, allowSelf, "collapse");
        Indicate(entry, entry.Hwnd);
        var result = Refusable(entry.Hwnd, () => _patternExecutor.Collapse(entry));
        _session.TouchActivity();
        return BuildActionResponse(before, result.Method, entry.Hwnd, includeSnapshot);
    }

    /// <summary>ADR-0006: a part of the text, by default the first <see cref="TextPart.DefaultLimit"/> characters.</summary>
    public object GetText(string refValue, int? start = null, int? limit = null)
    {
        if (start < 0 || limit < 1)
            throw new ToolException(ErrorCodes.InvalidArgument, "start must be 0 or more, and limit 1 or more.");

        _session.EnsureNotExpired();
        var (windowIndex, _) = RefFormat.Parse(refValue);
        var snapshotId = _session.GetCurrentSnapshotId(windowIndex);
        var entry = _session.RefTable.Resolve(refValue, snapshotId);
        var text = Refusable(entry.Hwnd, () => UiaSnapshotBuilder.IsPassword(entry.Element) ? null : _patternExecutor.GetText(entry));
        _session.TouchActivity();

        if (text is null)
            return new { ok = true, @ref = refValue, @protected = true }; // before start is compared: an error would tell the length
        if (start > text.Length)
            throw new ToolException(ErrorCodes.InvalidArgument, $"start is {start}, but the text has only {text.Length} characters now.",
                new Dictionary<string, object?> { ["total"] = text.Length });

        var part = TextPart.Of(text, start ?? 0, limit ?? TextPart.DefaultLimit);
        var more = part.End < text.Length;
        if (!more && start is null && limit is null)
            return new { ok = true, @ref = refValue, text };
        return new
        {
            ok = true,
            @ref = refValue,
            text = text[part.Start..part.End],
            start = part.Start,
            total = text.Length,
            truncated = more ? true : (bool?)null,
            nextStart = more ? part.End : (int?)null
        };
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
        int settleMs = 200, long minBytes = 1, string? changedSinceUtc = null, CancellationToken cancellationToken = default, CaptureRegion? region = null)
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
        string[] known = ["process-exists", "file-exists", "file-stable", "window-active", "window-closed", "element-exists", "element-enabled", "text-visible", "element-gone", "element-hidden", "value-equals", "region-stable", "region-changed"];
        if (!known.Contains(condition)) throw new ToolException(ErrorCodes.InvalidArgument, $"Unknown condition: {condition}");
        var regionWait = condition is "region-stable" or "region-changed" ? new RegionWait(condition == "region-stable", settleMs) : null;
        if (region is not null && regionWait is null)
            throw new ToolException(ErrorCodes.InvalidArgument, "A region is only for region-stable and region-changed.");
        if (region is not null && (region.X < 0 || region.Y < 0 || region.Width <= 0 || region.Height <= 0))
            throw new ToolException(ErrorCodes.InvalidArgument, "The region must start inside the window and have a width and a height above 0.");
        if (condition == "region-stable" && timeoutMs <= settleMs)
            throw new ToolException(ErrorCodes.InvalidArgument, "region-stable needs a timeoutMs above settleMs: it has to see the region unchanged for settleMs.");
        var osLevel = OsWaitConditions.IsOsLevelCondition(condition);
        if (!osLevel) await Dispatcher.InvokeAsync(() => { _session.EnsureNotExpired(); _windowEnumerator.ValidateHandle(handle); return true; }, cancellationToken);
        else if (string.IsNullOrWhiteSpace(target))
            throw new ToolException(ErrorCodes.InvalidArgument, "target is required for OS-level waits.");
        var readiness = new FileReadiness();
        var stopwatch = Stopwatch.StartNew();
        var delayMs = 50;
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
                // Asked once: it could close between two questions, and a closed window would be an error instead of "gone".
                if (condition != "window-closed" && !NativeMethods.IsWindow(handle))
                    return condition is "element-gone" or "element-hidden"
                        ? new { ok = true, condition, target, elapsedMs = (int)stopwatch.ElapsedMilliseconds }
                        : throw new ToolException(ErrorCodes.WindowGone, "Window closed while waiting.");
                if (regionWait is not null)
                {
                    var (look, began) = await Dispatcher.InvokeAsync(() =>
                    {
                        UiaCall.SetTarget(handle);
                        var start = stopwatch.Elapsed.TotalMilliseconds; // the look may have waited for its turn
                        try
                        {
                            return (Look(handle, region), start);
                        }
                        catch (ToolException ex) when (ex.Error.Code == ErrorCodes.CaptureFailed && !NativeMethods.IsWindow(handle))
                        {
                            throw new ToolException(ErrorCodes.WindowGone, "Window closed while waiting.");
                        }
                    }, cancellationToken);
                    if (regionWait.Observe(look, began, stopwatch.Elapsed.TotalMilliseconds))
                        return new { ok = true, condition, elapsedMs = (int)stopwatch.ElapsedMilliseconds, frameHash = look.Frame.Hash };
                    var left = timeoutMs - (int)stopwatch.ElapsedMilliseconds;
                    if (left <= 0) break;
                    await Task.Delay(Math.Min(regionWait.NextPause(stopwatch.Elapsed.TotalMilliseconds), left), cancellationToken);
                    continue;
                }
                try
                {
                    var outcome = await Dispatcher.InvokeAsync(() => EvaluateWaitCondition(handle, condition, target), cancellationToken);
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
        throw new ToolException(ErrorCodes.Timeout, $"wait_for timed out after {timeoutMs} ms.", osLevel ? null : RelatedWindows.Explain(handle));
    }

    private (string Ref, string Role, string? Name)? EvaluateWaitCondition(int handle, string condition, string? target)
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
            "element-gone" => FindGoneForWait(handle, target),
            "element-hidden" => FindGoneForWait(handle, target),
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

        var match = _snapshotBuilder.FindNamed(handle, root, target);
        if (match is null)
        {
            match = _snapshotBuilder.FindFirst(handle, root, e =>
                SafeProbe(() => e.Name?.Contains(target, StringComparison.OrdinalIgnoreCase) == true) ||
                SafeProbe(() => e.AutomationId?.Contains(target, StringComparison.OrdinalIgnoreCase) == true));
        }

        if (match is null)
            return null;

        if (requireEnabled && !match.IsEnabled)
            return null;

        if (requireVisible && match.IsOffscreen)
            return null;

        // Take a single snapshot only upon successful match to assign fresh valid refs
        var envelope = WholeSnapshot(handle, "window", "control", includeOffscreen: true);
        var registeredWinIdx = _session.TryGetWindowIndex(handle)!;
        var snapGuid = Guid.Parse(envelope.SnapshotId);
        try
        {
            var freshEntry = _session.RefTable.FindElement(registeredWinIdx.Value, snapGuid, "name", target, "contains", 0, out _);
            return (freshEntry.Ref, freshEntry.Node.Role, freshEntry.Node.Name);
        }
        catch
        {
            var node = _snapshotBuilder.RegisterElement(_session, handle, match);
            return (node.Ref, node.Role, node.Name);
        }
    }

    /// <summary>Null, so the wait goes on, unless a search that ran to its end found no such element on screen.</summary>
    private (string Ref, string Role, string? Name)? FindGoneForWait(int handle, string? target)
    {
        if (string.IsNullOrWhiteSpace(target))
            throw new ToolException(ErrorCodes.InvalidArgument, "target is required for this condition.");

        try
        {
            var root = _snapshotBuilder.Automation.FromHandle((nint)handle);
            if (root is not null)
            {
                var match = _snapshotBuilder.FindNamed(handle, root, target, whole: true);
                if (match is null || match.IsOffscreen)
                    return ("gone", "Element", target);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // No answer proves nothing: the window may hang, or the element was just replaced by a new one. The wait
            // looks again, and sees for itself when the window has closed.
        }

        return null;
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

        var match = _snapshotBuilder.FindFirst(handle, root, e =>
            SafeProbe(() => HasValue(e, target)) ||
            SafeProbe(() => e.Name == target));

        if (match is not null)
        {
            var node = _snapshotBuilder.RegisterElement(_session, handle, match);
            return (node.Ref, node.Role, node.Name);
        }

        return null;
    }

    /// <summary>Never true for a password field: that would tell whether a guess is right.</summary>
    internal static bool HasValue(FlaUI.Core.AutomationElements.AutomationElement element, string value)
    {
        if (!element.Patterns.Value.IsSupported)
            return false;
        using var live = FlaUI.Core.CacheRequest.ForceNoCache();
        return element.Patterns.Value.Pattern.Value.Value == value && !UiaSnapshotBuilder.IsProtected(element);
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

    /// <param name="window">The window of the ref, else the one that got the input. <c>snapshotDelta</c> shows it.</param>
    /// <param name="pressed">The window that Windows activated, when it is not <paramref name="window"/>: a drag can end in another one.</param>
    /// <param name="before">From <see cref="ActionEffects.Start"/> at the start of the call.</param>
    private object BuildActionResponse(EffectBaseline? before, string method, nint window, bool includeSnapshot, bool includeMethod = true,
        object? target = null, bool? submitted = null, bool? verified = null, nint? pressed = null)
    {
        var response = new Dictionary<string, object?> { ["ok"] = true };
        if (includeMethod)
            response["method"] = method;
        if (submitted is not null)
            response["submitted"] = submitted;
        if (verified is not null)
            response["verified"] = verified;
        if (target is not null)
            response["target"] = target;

        // The action has been carried out. What follows gets its own time, so that a slow action is not reported as a timeout.
        UiaCall.ReportProgress();
        var effect = Effects.Finish(before, pressed ?? window);
        response["effect"] = effect;
        if (!includeSnapshot)
            return response;

        try
        {
            response["snapshotDelta"] = Snapshot((int)window, "window", "control", includeOffscreen: false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Without this the error would look like one from before the action, and a retry would act twice.
            var error = (ex as ToolException)?.Error
                ?? ToolError.Create(ex is TimeoutException ? ErrorCodes.Timeout : ErrorCodes.InternalError, ex.Message);
            throw new ToolException(error.Code, $"The action was carried out, but the snapshot after it failed: {error.Message}",
                new Dictionary<string, object?>(error.Details ?? []) { ["outcomeUnknown"] = true, ["effect"] = effect });
        }
        return response;
    }
}
