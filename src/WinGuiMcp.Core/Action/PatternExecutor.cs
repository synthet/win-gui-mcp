using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Exceptions;
using FlaUI.Core.Patterns.Infrastructure;
using Microsoft.Extensions.Logging;
using WinGuiMcp.Common;
using WinGuiMcp.Platform;
using WinGuiMcp.Session;

namespace WinGuiMcp.Action;

public sealed class PatternExecutor
{
    private readonly InputSimulator _inputSimulator;
    private readonly WindowEnumerator _windowEnumerator;
    private readonly ILogger<PatternExecutor>? _logger;

    // Replaced by tests, which must not take the foreground.
    internal Func<AutomationElement, bool> HasFocus { get; init; } = IsFocusWithin;
    internal Action<nint> BringToFront { get; init; }
    internal Action<int, int, string, int> Wheel { get; init; }
    internal Func<int, int, nint> TopWindowAt { get; init; } = (x, y) => Root(NativeMethods.WindowFromPoint(new NativeMethods.POINT { X = x, Y = y }));
    internal Func<AutomationElement, nint> WindowOf { get; init; } = ContainingWindow;
    internal Func<AutomationElement, nint> HandleOf { get; init; } = NearestWindow;
    internal Func<RefEntry, nint, int, int, bool> IsInPopup { get; init; } = ShowsElementAt;

    /// <summary>The element with the keyboard focus. Set by <see cref="Tools.ToolService"/> unless a test has set it; without it typed text is not checked.</summary>
    internal Func<AutomationElement?>? FocusedElement { get; set; }
    internal Action<int> Wait { get; init; } = Thread.Sleep;
    internal Func<long> NowMs { get; init; } = () => (long)System.Diagnostics.Stopwatch.GetElapsedTime(0).TotalMilliseconds;

    public PatternExecutor(
        InputSimulator inputSimulator,
        WindowEnumerator windowEnumerator,
        ILogger<PatternExecutor>? logger = null)
    {
        _inputSimulator = inputSimulator;
        _windowEnumerator = windowEnumerator;
        _logger = logger;
        BringToFront = hwnd => _windowEnumerator.FocusWindow(hwnd);
        Wheel = _inputSimulator.ScrollWheel;
    }

    public ActionResult Click(RefEntry entry, string button, int clickCount)
    {
        if (!entry.Element.IsEnabled)
            throw new ToolException(ErrorCodes.ElementNotEnabled, $"Element {entry.Ref} is not enabled.");

        try
        {
            if (entry.Element.IsOffscreen)
                throw new ToolException(ErrorCodes.VisibilityMismatch, $"Element {entry.Ref} is offscreen.");
        }
        catch (PropertyNotSupportedException)
        {
            // Some dialog controls (e.g. Save As filename) omit IsOffscreen.
        }

        if (button == "left" && clickCount == 1)
        {
            // Invoke uses the real mouse here, and does nothing at all in Windows Forms of today's .NET.
            if (ClassicControl.BoxOf(ClassicControl.ListOf(entry.Element)) is not 0 and var box)
                return ChooseInBox(entry.Element, box);

            if (entry.Element.Patterns.Invoke.IsSupported)
            {
                Act(entry, entry.Element.Patterns.Invoke, p => p.Invoke());
                return new ActionResult { Method = "InvokePattern" };
            }

            if (entry.Element.Patterns.Toggle.IsSupported)
            {
                Act(entry, entry.Element.Patterns.Toggle, p => p.Toggle());
                return new ActionResult { Method = "TogglePattern" };
            }

            if (entry.Element.Patterns.SelectionItem.IsSupported)
            {
                Act(entry, entry.Element.Patterns.SelectionItem, p => p.Select());
                return new ActionResult { Method = "SelectionItemPattern" };
            }

            if (entry.Element.Patterns.ExpandCollapse.IsSupported)
            {
                var collapsed = entry.Element.Patterns.ExpandCollapse.Pattern.ExpandCollapseState.Value == ExpandCollapseState.Collapsed;
                Act(entry, entry.Element.Patterns.ExpandCollapse, p => { if (collapsed) p.Expand(); else p.Collapse(); });
                return new ActionResult { Method = "ExpandCollapsePattern" };
            }
        }

        BringToFront(entry.Hwnd);
        EnsureBboxInCapturedFrame(entry);
        var (x, y) = entry.Bbox.Center;
        EnsureOnTop(entry, x, y);
        _inputSimulator.ClickAt(x, y, button, clickCount);
        return new ActionResult { Method = "SendInput" };
    }

    /// <summary>
    /// Gets the pattern, then acts on it. Reading an element can block until the call is reported as timed out, so this
    /// checks between the two that the call may still act.
    /// </summary>
    private static void Act<T>(RefEntry entry, IAutomationPattern<T> pattern, Action<T> act) where T : IPattern
    {
        var native = pattern.Pattern;
        UiaCall.ThrowIfAbandoned();
        try
        {
            act(native);
        }
        catch (Exception ex) when (UiaCall.MayGoOnAfter(ex) && !IsRefusal(ex))
        {
            throw MayHaveActed(entry.Hwnd, ex);
        }
    }

    /// <summary>
    /// The answers with which an application turns a call down. After any other error it may have carried the call out, for
    /// example when a click closes the window of the button.
    /// </summary>
    internal static bool IsRefusal(Exception error) =>
        error is InvalidOperationException and not ObjectDisposedException
            or System.NotSupportedException or FlaUI.Core.Exceptions.NotSupportedException or NotImplementedException
            or FlaUI.Core.Exceptions.ElementNotEnabledException;

    /// <summary>For an error that came from the action itself. It gives the type and code, because UI Automation errors often have no text.</summary>
    internal static ToolException MayHaveActed(nint window, Exception error) =>
        new ToolException(error is InvalidOperationException and not ObjectDisposedException ? ErrorCodes.InvalidState : ErrorCodes.InternalError,
            $"The application answered with an error ({error.GetType().Name}, 0x{(error.InnerException ?? error).HResult:X8}), but it may have carried out the action. Look at the window before you repeat it.",
            RelatedWindows.Explain(window)).AfterActing();

    private static void Focus(AutomationElement element)
    {
        UiaCall.ThrowIfAbandoned();
        element.Focus();
    }

    /// <summary>Focuses if the element allows it. A UIA timeout is not caught: the application hangs, so nothing may follow.</summary>
    private static void TryFocus(AutomationElement element)
    {
        try { Focus(element); } catch (Exception ex) when (UiaCall.MayGoOnAfter(ex)) { }
    }

    /// <summary>
    /// Focuses, then writes. False when either fails and another way may be tried; <paramref name="failed"/> is the error of
    /// the write itself. A UIA timeout is not caught: the write may have happened.
    /// </summary>
    internal static bool TryWrite(System.Action focus, System.Action write, out Exception? failed)
    {
        failed = null;
        try
        {
            focus();
            try
            {
                write();
            }
            catch (Exception ex) when (UiaCall.MayGoOnAfter(ex))
            {
                failed = ex;
                return false;
            }
            return true;
        }
        catch (Exception ex) when (UiaCall.MayGoOnAfter(ex))
        {
            return false;
        }
    }

    public ActionResult SetValue(RefEntry entry, string value)
    {
        Exception? failed = null;
        if (entry.Element.Patterns.Value.IsSupported)
        {
            var valPattern = entry.Element.Patterns.Value.Pattern;
            var isReadOnly = false;
            try { isReadOnly = valPattern.IsReadOnly.Value; } catch { }
            if (!isReadOnly)
            {
                ClassicControl? classic = null;
                string? before = null;
                if (TryWrite(() => Focus(entry.Element), () =>
                    {
                        classic = Classic(entry.Element, value);
                        before = classic is null && IsClassicList(entry.Element) ? ReadValue(entry.Element) : null;
                        Write(valPattern, classic, value);
                    }, out failed))
                {
                    if (before is not null)
                        CheckChosen(value, before, ReadValue(entry.Element));
                    return new ActionResult { Method = MethodOf(classic) };
                }
                if (failed is ToolException)
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failed); // it says itself what has happened
            }
        }

        // The same value may be set again another way, but once the first try may have worked, a second one that fails must say so.
        var unclear = failed is not null && !IsRefusal(failed);
        try
        {
            if (SetRangeValue(entry, value) is { } result)
                return result;
        }
        catch (Exception ex) when (unclear && UiaCall.MayGoOnAfter(ex))
        {
        }

        if (unclear)
            throw MayHaveActed(entry.Hwnd, failed!);
        if (failed is InvalidOperationException)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failed);
        throw new ToolException(ErrorCodes.PatternNotSupported, $"Element {entry.Ref} does not support writable ValuePattern or RangeValuePattern.");
    }

    /// <summary>Null for every control whose application notices a ValuePattern write, and when the control cannot be asked.</summary>
    private static ClassicControl? Classic(AutomationElement element, string value)
    {
        try { return ClassicControl.For(element, value); }
        catch (System.ComponentModel.Win32Exception) { return null; } // for example an application with higher rights
    }

    private static void Write(FlaUI.Core.Patterns.IValuePattern pattern, ClassicControl? classic, string value)
    {
        UiaCall.ThrowIfAbandoned();
        if (classic is null)
            pattern.SetValue(value);
        else
            classic.Write();
    }

    private static string MethodOf(ClassicControl? classic) => classic is null ? "ValuePattern" : "WindowMessage";

    /// <summary>
    /// A drop-down list or combo box that is a Windows control, also inside Windows Forms. Not a table cell or date field, which
    /// UI Automation calls a combo box too: a cell can take a code and show the name for it.
    /// </summary>
    private static bool IsClassicList(AutomationElement element) =>
        element.Properties.ControlType.ValueOrDefault == ControlType.ComboBox && element.Properties.FrameworkId.ValueOrDefault is "Win32" or "WinForm"
        && element.Properties.ClassName.ValueOrDefault?.Contains("COMBOBOX", StringComparison.OrdinalIgnoreCase) is true;

    /// <summary>
    /// A classic drop-down list takes the first item that begins with the value, even when a later one matches exactly, or
    /// none. It reports success each time.
    /// </summary>
    /// <param name="after">Null when the list could not be read any more, which proves nothing.</param>
    internal static void CheckChosen(string value, string before, string? after)
    {
        const StringComparison sameText = StringComparison.InvariantCultureIgnoreCase;
        if (after is null || string.Equals(after.Trim(), value.Trim(), sameText))
            return;
        // Every item that begins with the value would have been taken, so an unchanged text that does not begin with it means: none.
        if (after == before && (value.Length == 0 || !after.StartsWith(value, sameText)))
            throw new ToolException(ErrorCodes.InvalidArgument, "The list has no item with this name. Nothing was changed. Expand it and take a snapshot to see its items.");
        throw new ToolException(ErrorCodes.InvalidArgument, "The list shows another item, usually the first one that begins with this value. Read it with get_text. The list has the focus now: to choose a later item, use press_key with the handle of the window and the arrow keys.").AfterActing();
    }

    /// <summary>Null when the element has no RangeValuePattern.</summary>
    private static ActionResult? SetRangeValue(RefEntry entry, string value)
    {
        if (!entry.Element.Patterns.RangeValue.IsSupported)
            return null;
        if (!double.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out var num) &&
            !double.TryParse(value, out num))
            throw new ToolException(ErrorCodes.InvalidArgument, $"Value '{value}' cannot be parsed as a number for RangeValuePattern.");
        Focus(entry.Element);
        Act(entry, entry.Element.Patterns.RangeValue, p => p.SetValue(num));
        return new ActionResult { Method = "RangeValuePattern" };
    }

    public ActionResult Toggle(RefEntry entry)
    {
        if (!entry.Element.Patterns.Toggle.IsSupported)
            throw new ToolException(ErrorCodes.PatternNotSupported, $"Element {entry.Ref} does not support TogglePattern.");
        Act(entry, entry.Element.Patterns.Toggle, p => p.Toggle());
        return new ActionResult { Method = "TogglePattern" };
    }

    public ActionResult Select(RefEntry entry)
    {
        if (!entry.Element.Patterns.SelectionItem.IsSupported)
            throw new ToolException(ErrorCodes.PatternNotSupported, $"Element {entry.Ref} does not support SelectionItemPattern.");
        if (ClassicControl.ListOf(entry.Element) is not 0 and var list)
            return ClassicControl.BoxOf(list) is not 0 and var box
                ? ChooseInBox(entry.Element, box)
                : throw new ToolException(ErrorCodes.PatternNotSupported, "The box of this list was not found, and selecting the item would only highlight it. Use click.");
        Act(entry, entry.Element.Patterns.SelectionItem, p => p.Select());
        return new ActionResult { Method = "SelectionItemPattern" };
    }

    private static ActionResult ChooseInBox(AutomationElement item, nint box)
    {
        var classic = ClassicControl.ForItem(box, item);
        UiaCall.ThrowIfAbandoned();
        classic.Write();
        return new ActionResult { Method = "WindowMessage" };
    }

    public ActionResult Expand(RefEntry entry)
    {
        if (!entry.Element.Patterns.ExpandCollapse.IsSupported)
            throw new ToolException(ErrorCodes.PatternNotSupported, $"Element {entry.Ref} does not support ExpandCollapsePattern.");
        Act(entry, entry.Element.Patterns.ExpandCollapse, p => p.Expand());
        return new ActionResult { Method = "ExpandCollapsePattern" };
    }

    public ActionResult Collapse(RefEntry entry)
    {
        if (!entry.Element.Patterns.ExpandCollapse.IsSupported)
            throw new ToolException(ErrorCodes.PatternNotSupported, $"Element {entry.Ref} does not support ExpandCollapsePattern.");
        Act(entry, entry.Element.Patterns.ExpandCollapse, p => p.Collapse());
        return new ActionResult { Method = "ExpandCollapsePattern" };
    }

    public string GetText(RefEntry entry)
    {
        if (entry.Element.Patterns.Text.IsSupported)
        {
            return entry.Element.Patterns.Text.Pattern.DocumentRange?.GetText(-1) ?? string.Empty;
        }
        if (entry.Element.Patterns.Value.IsSupported)
        {
            return entry.Element.Patterns.Value.Pattern.Value.Value ?? string.Empty;
        }
        return entry.Element.Name ?? string.Empty;
    }

    /// <summary>
    /// Types into <paramref name="entry"/> or, without one, the foreground window. With a ref, keyboard input (Ctrl+A,
    /// text, Enter) is sent only after keyboard focus is confirmed on the element or a descendant; otherwise
    /// <c>FocusFailed</c> and nothing is sent. The ValuePattern path replaces the value unless <paramref name="append"/>.
    /// <c>submit</c> presses Enter only when focus is confirmed on the target; <see cref="ActionResult.Submitted"/> says
    /// whether it did.
    /// </summary>
    public ActionResult TypeText(RefEntry? entry, string text, bool clearFirst, bool submit, string method = "auto", bool append = false, nint? window = null)
    {
        var sentBefore = _inputSimulator.SentCount;
        var written = false;
        try
        {
            return TypeText(entry, text, clearFirst, submit, method, append, window, ref written);
        }
        catch (ToolException ex) when (written || _inputSimulator.SentCount != sentBefore)
        {
            throw ex.AfterActing();
        }
    }

    /// <param name="written">Set once the ValuePattern has written the value.</param>
    private ActionResult TypeText(RefEntry? entry, string text, bool clearFirst, bool submit, string method, bool append, nint? window, ref bool written)
    {
        var normMethod = (method ?? "auto").ToLowerInvariant();
        if (normMethod is not ("auto" or "pattern" or "keyboard"))
            throw new ToolException(ErrorCodes.InvalidArgument, $"Invalid method '{method}'. Expected auto, pattern, or keyboard.");

        if (entry is not null && normMethod is "auto" or "pattern")
        {
            if (entry.Element.Patterns.Value.IsSupported)
            {
                var valPattern = entry.Element.Patterns.Value.Pattern;
                var isReadOnly = false;
                try { isReadOnly = valPattern.IsReadOnly.Value; } catch { }

                if (!isReadOnly)
                {
                    string? before = null, composed = null;
                    try
                    {
                        TryFocus(entry.Element);
                        before = valPattern.Value.Value ?? string.Empty;
                        composed = ComposeValue(before, text, clearFirst, append);
                    }
                    catch (Exception ex) when (normMethod == "auto" && UiaCall.MayGoOnAfter(ex))
                    {
                        // Nothing was written, so the keyboard may do it. Not after a UIA timeout: the application hangs.
                    }
                    // Outside the try: a list without this item must not get the text from the keyboard, where each letter chooses an item.
                    var classic = composed is null ? null : Classic(entry.Element, composed);
                    if (composed is not null)
                    {
                        UiaCall.ThrowIfAbandoned();
                        try
                        {
                            Write(valPattern, classic, composed);
                            written = true;
                        }
                        catch (Exception ex) when (ex is not ToolException && UiaCall.MayGoOnAfter(ex))
                        {
                            // The value can be there in spite of the error, for example when the application's own change
                            // handler failed. Only a field that still holds the old text shows that nothing was written; one
                            // that cannot be read (null), such as a password, does not.
                            var after = ReadValue(entry.Element);
                            if (after != before || after == composed)
                                throw MayHaveActed(entry.Hwnd, ex);
                            if (normMethod == "pattern")
                                throw;
                        }
                    }

                    // Outside the try: when Enter fails, the value is there already and must not be typed as well.
                    if (written)
                        return new ActionResult { Method = MethodOf(classic), Submitted = submit ? TrySubmit(entry) : null };
                }
                else if (normMethod == "pattern")
                {
                    throw new ToolException(ErrorCodes.PatternNotSupported, $"Element {entry.Ref} ValuePattern is read-only.");
                }
            }
            else if (normMethod == "pattern")
            {
                throw new ToolException(ErrorCodes.PatternNotSupported, $"Element {entry.Ref} does not support ValuePattern.");
            }
        }

        if (entry is not null)
        {
            // Refuse before FocusWindow: bringing the window forward can send an Alt tap to the current foreground app.
            if (IsKeyboardFocusable(entry.Element) == false)
                throw NotFocused(entry, "is not keyboard-focusable");
            BringToFront(entry.Hwnd);

            TryFocus(entry.Element);
            // Read before the focus check, so a window that comes up after the check is noticed.
            var front = _inputSimulator.Foreground();
            var focused = HasFocus(entry.Element);

            // Some controls take focus only when clicked; click once, then check again.
            if (!focused && entry.Bbox.Width > 0 && entry.Bbox.Height > 0)
            {
                EnsureBboxInCapturedFrame(entry);
                var (cx, cy) = entry.Bbox.Center;
                EnsureOnTop(entry, cx, cy);
                _inputSimulator.ClickAt(cx, cy, "left", 1);
                Thread.Sleep(50);
                front = _inputSimulator.Foreground();
                focused = HasFocus(entry.Element);
            }

            if (!focused)
                throw NotFocused(entry, "did not take keyboard focus");

            var field = FieldToRead(front, text);
            if (clearFirst)
                _inputSimulator.SelectAll(front);
            _inputSimulator.TypeUnicode(text, front, KeepPace(field));
            var arrived = CheckTyped(field, text, clearFirst);
            return new ActionResult { Method = "SendInput", Verified = arrived, Submitted = submit ? TrySubmit(entry) : null };
        }

        // No ref: input goes to the foreground window. The caller guards it, and focuses it when it named a window.
        var receiver = window ?? _inputSimulator.Foreground();
        var focusedField = FieldToRead(receiver, text);
        if (clearFirst)
            _inputSimulator.SelectAll(receiver);

        _inputSimulator.TypeUnicode(text, receiver, KeepPace(focusedField));
        var verified = CheckTyped(focusedField, text, clearFirst);
        var submitted = submit && _inputSimulator.Foreground() == receiver;
        if (submitted)
            _inputSimulator.SendEnter();

        return new ActionResult { Method = "SendInput", Verified = verified, Submitted = submit ? submitted : null };
    }

    private const int MaxCheckedLength = 20_000;

    /// <summary>
    /// The focused field and its value before typing; null when it cannot be read. Never a password field. Reading is
    /// only a help here, so an error does not stop the typing (a call that never returns still runs into its deadline).
    /// </summary>
    private (AutomationElement Element, string Before)? FieldToRead(nint window, string text)
    {
        if (FocusedElement is null || text.Length == 0)
            return null;
        try
        {
            if (FocusedElement() is not { } element || WindowOf(element) != Root(window) || Perception.UiaSnapshotBuilder.IsProtected(element))
                return null;
            if (!element.Patterns.Value.IsSupported || element.Patterns.Value.Pattern.IsReadOnly.Value)
                return null;
            var value = element.Patterns.Value.Pattern.Value.Value ?? string.Empty;
            return value.Length <= MaxCheckedLength ? (element, value) : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>
    /// Waits after each character until the field has changed. An application that is busy for a moment, as Notepad is after a
    /// space, otherwise reads a later character in place of an earlier one. Typing goes on with the fixed pause alone when two
    /// characters in a row did not show, because the field does not tell, or when the waits add up to too much: each character
    /// restarts the deadline of the call. A UIA timeout is not caught: the application hangs.
    /// </summary>
    private Action<char>? KeepPace((AutomationElement Element, string Before)? field)
    {
        if (field is not var (element, last))
            return null;

        const int stepMs = 10, giveUpMs = 500, maxMisses = 2, budgetMs = 30_000;
        var misses = 0;
        long spentMs = 0;
        return ch =>
        {
            // The first half of a character such as an emoji may not show on its own.
            if (misses >= maxMisses || spentMs >= budgetMs || char.IsHighSurrogate(ch))
                return;
            var startMs = NowMs();
            for (var waited = 0; ; waited += stepMs)
            {
                var now = ReadValue(element);
                var tookMs = Math.Max(waited, NowMs() - startMs);
                if (now is null)
                {
                    misses = maxMisses;
                    return;
                }
                if (now != last)
                {
                    (last, misses) = (now, 0);
                    spentMs += tookMs;
                    return;
                }
                if (tookMs >= giveUpMs)
                {
                    misses++;
                    spentMs += tookMs;
                    return;
                }
                Wait(stepMs);
            }
        };
    }

    /// <summary>
    /// Waits until the field holds the typed text. True when it does, null when the field does not tell. Runs before Enter, so
    /// that a wrong text is not submitted. A UIA timeout is not caught: the application hangs, so nothing may follow.
    /// </summary>
    private bool? CheckTyped((AutomationElement Element, string Before)? field, string text, bool cleared)
    {
        // A line break or tab can submit the field or leave it.
        if (field is not var (element, before) || text.Any(char.IsControl))
            return null;

        // A result is final once the field has stopped changing. The limits stay well below the 15 s a call may be silent.
        const int stepMs = 50, unknownQuietMs = 1000, wrongQuietMs = 2000, giveUpMs = 8000;
        var startMs = NowMs();
        string? last = null;
        var sawWrongText = false;
        for (int waited = 0, quiet = 0; ; waited += stepMs, quiet += stepMs)
        {
            var after = HasFocus(element) ? ReadValue(element) : null; // the text may have moved the focus on
            if (after is null)
                return sawWrongText ? throw WrongText(text, last!) : null;
            if (after != last)
                (last, quiet) = (after, 0);

            var result = TypedText.Compare(before, after, text, cleared);
            if (result == TypedTextResult.Arrived)
                return true;
            sawWrongText |= result == TypedTextResult.Mismatch;
            if (quiet >= (result == TypedTextResult.Unknown ? unknownQuietMs : wrongQuietMs) || waited >= giveUpMs || NowMs() - startMs >= giveUpMs)
                return result == TypedTextResult.Unknown && !sawWrongText ? null : throw WrongText(text, after);
            Wait(stepMs);
        }
    }

    /// <summary>Null when the field has become a password field or cannot be read.</summary>
    private static string? ReadValue(AutomationElement element)
    {
        try
        {
            return Perception.UiaSnapshotBuilder.IsPassword(element) ? null : element.Patterns.Value.Pattern.Value.Value ?? string.Empty;
        }
        catch (Exception ex) when (UiaCall.MayGoOnAfter(ex))
        {
            return null;
        }
    }

    private static ToolException WrongText(string typed, string field) => new(ErrorCodes.TextMismatch,
        "The field does not hold the text as it was typed. Characters were lost or mixed up, or the application changed them. Enter was not sent.",
        new Dictionary<string, object?> { ["typedLength"] = typed.Length, ["fieldLength"] = field.Length });

    /// <summary>ValuePattern value for type_text: replace, unless <paramref name="append"/> (and not <paramref name="clearFirst"/>).</summary>
    internal static string ComposeValue(string? current, string text, bool clearFirst, bool append) =>
        append && !clearFirst ? (current ?? string.Empty) + text : text;

    private bool TrySubmit(RefEntry entry)
    {
        if (!HasFocus(entry.Element))
            return false;
        _inputSimulator.SendEnter();
        return true;
    }

    private static ToolException NotFocused(RefEntry entry, string why) =>
        new(ErrorCodes.FocusFailed, $"Element {entry.Ref} {why}; nothing was typed.", new Dictionary<string, object?> { ["ref"] = entry.Ref });

    private static bool? IsKeyboardFocusable(AutomationElement element)
    {
        try
        {
            return element.Properties.IsKeyboardFocusable.TryGetValue(out var f) ? f : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>True when the element, or an element inside it, has keyboard focus. A UIA timeout is not caught: it says nothing about the focus.</summary>
    internal static bool IsFocusWithin(AutomationElement element)
    {
        try
        {
            if (element.Properties.HasKeyboardFocus.TryGetValue(out var hf) && hf)
                return true;
        }
        catch (Exception ex) when (UiaCall.MayGoOnAfter(ex)) { }

        try
        {
            var walker = element.Automation.TreeWalkerFactory.GetRawViewWalker();
            var current = element.Automation.FocusedElement();
            for (var depth = 0; current is not null && depth < 64; depth++)
            {
                if (current.Equals(element))
                    return true;
                current = walker.GetParent(current);
            }
        }
        catch (Exception ex) when (UiaCall.MayGoOnAfter(ex)) { }

        return false;
    }

    public ActionResult Scroll(RefEntry? entry, int? pointX, int? pointY, string direction, int amount)
    {
        var normDir = direction.ToLowerInvariant();
        if (normDir is not ("up" or "down" or "left" or "right"))
            throw new ToolException(ErrorCodes.InvalidArgument, $"Invalid scroll direction '{direction}'. Expected up, down, left, or right.");

        var steps = Math.Max(1, amount);
        var done = 0;
        if (entry is not null && entry.Element.Patterns.Scroll.IsSupported)
        {
            try
            {
                var scrollPattern = entry.Element.Patterns.Scroll.Pattern;
                var hAmount = normDir switch
                {
                    "left" => ScrollAmount.SmallDecrement,
                    "right" => ScrollAmount.SmallIncrement,
                    _ => ScrollAmount.NoAmount
                };
                var vAmount = normDir switch
                {
                    "up" => ScrollAmount.SmallDecrement,
                    "down" => ScrollAmount.SmallIncrement,
                    _ => ScrollAmount.NoAmount
                };
                for (; done < steps; done++)
                {
                    UiaCall.ThrowIfAbandoned();
                    scrollPattern.Scroll(hAmount, vAmount);
                }
                return new ActionResult { Method = "ScrollPattern" };
            }
            catch (Exception ex) when (UiaCall.MayGoOnAfter(ex)) // after a UIA timeout it may have scrolled already
            {
                // Fall back to mouse wheel simulation for the steps that are left.
            }
        }

        try
        {
            return ScrollByWheel(entry, pointX, pointY, normDir, steps - done);
        }
        catch (ToolException ex) when (done > 0)
        {
            throw ex.AfterActing();
        }
    }

    private ActionResult ScrollByWheel(RefEntry? entry, int? pointX, int? pointY, string direction, int clicks)
    {
        int x, y;
        if (entry is not null)
        {
            BringToFront(entry.Hwnd);
            EnsureBboxInCapturedFrame(entry);
            (x, y) = entry.Bbox.Center;
            EnsureOnTop(entry, x, y);
        }
        else if (pointX.HasValue && pointY.HasValue)
        {
            x = pointX.Value;
            y = pointY.Value;
        }
        else
        {
            throw new ToolException(ErrorCodes.InvalidArgument, "Either ref or point (x, y) is required for scroll.");
        }

        Wheel(x, y, direction, clicks);
        return new ActionResult { Method = "SendInput" };
    }

    public ActionResult Drag(
        RefEntry? sourceEntry,
        int? startX,
        int? startY,
        RefEntry? targetEntry,
        int? endX,
        int? endY,
        string button = "left")
    {
        int sx, sy, ex, ey;
        if (sourceEntry is not null)
        {
            BringToFront(sourceEntry.Hwnd);
            EnsureBboxInCapturedFrame(sourceEntry);
            (sx, sy) = sourceEntry.Bbox.Center;
        }
        else if (startX.HasValue && startY.HasValue)
        {
            sx = startX.Value;
            sy = startY.Value;
        }
        else
        {
            throw new ToolException(ErrorCodes.InvalidArgument, "Source ref or (startX, startY) is required for drag.");
        }

        if (targetEntry is not null)
        {
            EnsureBboxInCapturedFrame(targetEntry);
            (ex, ey) = targetEntry.Bbox.Center;
        }
        else if (endX.HasValue && endY.HasValue)
        {
            ex = endX.Value;
            ey = endY.Value;
        }
        else
        {
            throw new ToolException(ErrorCodes.InvalidArgument, "Target ref or (endX, endY) is required for drag.");
        }

        // Both ends before the button goes down: a drag cannot be stopped halfway.
        if (sourceEntry is not null)
            EnsureOnTop(sourceEntry, sx, sy);
        if (targetEntry is not null)
            EnsureOnTop(targetEntry, ex, ey);
        _inputSimulator.Drag(sx, sy, ex, ey, button);
        return new ActionResult { Method = "SendInput" };
    }

    /// <summary>
    /// Refuses mouse input for an element when another window is on top at that point, because that window would get it.
    /// An element can also live in a window of its own, such as an open drop-down list. A dialog that the application
    /// put over the element is another window. Call it right before the input: bringing a window forward changes the order.
    /// </summary>
    private void EnsureOnTop(RefEntry entry, int x, int y)
    {
        var window = Root(entry.Hwnd);
        nint? own = null;
        nint top, asked = 0;
        for (var waited = 0; ; waited += 50)
        {
            top = TopWindowAt(x, y);
            if (top != 0 && (top == window || top == (own ??= WindowOf(entry.Element))))
                return;
            if (top != 0 && top != asked && IsInPopup(entry, asked = top, x, y) && TopWindowAt(x, y) == top)
                return; // still on top after the question, which takes a while
            if (waited >= 200)
                break;
            Thread.Sleep(50); // the order may still be settling after the focus change
        }

        NativeMethods.GetWindowThreadProcessId(top, out var pid);
        throw new ToolException(ErrorCodes.VisibilityMismatch,
            top == 0
                ? $"No window is at the center of element {entry.Ref}, so no mouse input was sent."
                : $"Window {top} '{WindowEnumerator.GetWindowTitle(top)}' ({WindowEnumerator.GetProcessName((int)pid)}) covers the center of element {entry.Ref}, so no mouse input was sent.",
            RelatedWindows.Explain(entry.Hwnd));
    }

    /// <summary>Only against a tree without an end: the pages of a browser can be deeper than 64 levels.</summary>
    private const int MaxDepth = 512;

    /// <summary>The top-level window that an element is really in; 0 when that cannot be read. A UIA timeout is not caught.</summary>
    internal static nint ContainingWindow(AutomationElement element) => NearestWindow(element) is not 0 and var window ? Root(window) : 0;

    /// <summary>The window of the element itself, else of the nearest element around it that has one. It can be a child window.</summary>
    internal static nint NearestWindow(AutomationElement element)
    {
        try
        {
            var walker = element.Automation.TreeWalkerFactory.GetRawViewWalker();
            var current = element;
            for (var depth = 0; current is not null && depth < MaxDepth; depth++)
            {
                if (current.Properties.NativeWindowHandle.TryGetValue(out var hwnd) && hwnd != 0)
                    return hwnd;
                current = walker.GetParent(current);
            }
        }
        catch (Exception ex) when (UiaCall.MayGoOnAfter(ex)) { }
        return 0;
    }

    /// <summary>
    /// True when a popup of the application shows the element itself at that point. WPF lists the items of an open
    /// drop-down under the main window, so <see cref="ContainingWindow"/> does not find the popup. In the popup's own tree
    /// each item is there a second time, with another id. A UIA timeout is not caught.
    /// </summary>
    internal static bool ShowsElementAt(RefEntry entry, nint popup, int x, int y)
    {
        try
        {
            // Do not ask another application, which may hang. What sticks out of the popup is under it, not in it.
            NativeMethods.GetWindowThreadProcessId(popup, out var pid);
            if (pid == 0 || !entry.Element.Properties.ProcessId.TryGetValue(out var elementPid) || elementPid != (int)pid
                || !NativeMethods.GetWindowRect(popup, out var frame) || !entry.Element.Properties.BoundingRectangle.TryGetValue(out var box)
                || box.Left < frame.Left - 2 || box.Top < frame.Top - 2 || box.Right > frame.Right + 2 || box.Bottom > frame.Bottom + 2) // 2 px for rounding
                return false;

            var automation = entry.Element.Automation;
            var walker = automation.TreeWalkerFactory.GetRawViewWalker();
            var current = automation.FromPoint(new System.Drawing.Point(x, y));
            var twin = false;
            for (var depth = 0; current is not null && depth < 64; depth++)
            {
                // An item can lead out of the popup to its combo box and what is around that. The popup only covers those.
                if (current.Properties.ControlType.ValueOrDefault == ControlType.ComboBox)
                    return false;
                if (automation.Compare(current, entry.Element))
                    return true;
                // The edge of a window. Go no further: UIA lists a dialog under its owner, but the dialog does not show
                // the owner. A twin counts only in a WPF popup, because a dialog can have the same button at the same place.
                if (current.Properties.NativeWindowHandle.TryGetValue(out var hwnd) && hwnd != 0)
                    return twin && hwnd == popup
                        && current.Properties.FrameworkId.ValueOrDefault == "WPF" && current.Properties.ClassName.ValueOrDefault == "Popup";
                twin |= IsTwin(current, entry.Element);
                current = walker.GetParent(current);
            }
        }
        catch (Exception ex) when (UiaCall.MayGoOnAfter(ex)) { }
        return false;
    }

    private static bool IsTwin(AutomationElement a, AutomationElement b) =>
        a.Properties.BoundingRectangle.TryGetValue(out var box) && !box.IsEmpty && b.Properties.BoundingRectangle.TryGetValue(out var other) && box == other
        && a.Properties.ControlType.ValueOrDefault == b.Properties.ControlType.ValueOrDefault
        && a.Properties.ClassName.ValueOrDefault == b.Properties.ClassName.ValueOrDefault
        && a.Properties.Name.ValueOrDefault == b.Properties.Name.ValueOrDefault;

    private static nint Root(nint window) => NativeMethods.GetAncestor(window, NativeMethods.GA_ROOT) is var root && root != 0 ? root : window;

    private void EnsureBboxInCapturedFrame(RefEntry entry)
    {
        if (!NativeMethods.GetWindowRect(entry.Hwnd, out var frame) || frame.Width <= 0 || frame.Height <= 0)
            throw new ToolException(ErrorCodes.CaptureFailed, "Could not read the window frame before SendInput.");

        var overflow = FrameReconciler.Measure(entry.Bbox, frame.Left, frame.Top, frame.Right, frame.Bottom);
        if (overflow.Max > FrameReconciler.LogThresholdPx)
        {
            _logger?.LogWarning(
                "UIA bbox vs capture frame disagree by {OverflowPx} px (left={Left}, top={Top}, right={Right}, bottom={Bottom}) hwnd={Hwnd}",
                overflow.Max,
                overflow.Left,
                overflow.Top,
                overflow.Right,
                overflow.Bottom,
                entry.Hwnd);
        }

        if (!FrameReconciler.CenterInside(entry.Bbox, frame.Left, frame.Top, frame.Right, frame.Bottom))
        {
            throw new ToolException(
                ErrorCodes.VisibilityMismatch,
                $"Element {entry.Ref} bbox center is outside the captured window frame.");
        }
    }
}

public sealed class ActionResult
{
    public required string Method { get; init; }
    /// <summary>type_text: whether Enter was sent for <c>submit</c>; null when <c>submit</c> was not requested.</summary>
    public bool? Submitted { get; init; }
    /// <summary>type_text by keyboard: true when the field was read back and holds the text; null when it could not be checked.</summary>
    public bool? Verified { get; init; }
}
