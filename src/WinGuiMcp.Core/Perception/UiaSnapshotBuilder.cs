using System.Diagnostics;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Conditions;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using WinGuiMcp.Common;
using WinGuiMcp.Platform;
using WinGuiMcp.Session;

namespace WinGuiMcp.Perception;

public sealed class UiaSnapshotBuilder : IDisposable
{
    private const int DefaultMaxDepth = 32;
    private const int MaxSearchDepth = 100;

    private static readonly HashSet<ControlType> InteractiveTypes =
    [
        ControlType.Button,
        ControlType.CheckBox,
        ControlType.ComboBox,
        ControlType.Edit,
        ControlType.Hyperlink,
        ControlType.ListItem,
        ControlType.MenuItem,
        ControlType.RadioButton,
        ControlType.Slider,
        ControlType.Spinner,
        ControlType.TabItem,
        ControlType.TreeItem,
        ControlType.DataItem,
        ControlType.Document
    ];

    private volatile Lazy<UIA3Automation> _automation = NewAutomation();

    private static Lazy<UIA3Automation> NewAutomation() => new(() => new UIA3Automation());

    public UIA3Automation Automation
    {
        get
        {
            UiaCall.ThrowIfAbandoned();
            return _automation.Value;
        }
    }

    // Replaced by tests, which have no window.
    internal Func<AutomationElement, AutomationElement[]> ReadChildren { get; init; } = OwnChildren;
    internal Func<UIA3Automation, nint, AutomationElement> Attach { get; init; } = (automation, handle) => automation.FromHandle(handle);
    internal Func<UIA3Automation, AutomationElement?> Focused { get; init; } = automation => automation.FocusedElement();
    internal Func<AutomationElement, nint> TopWindowOf { get; init; } = Action.PatternExecutor.ContainingWindow;

    /// <summary>
    /// After a provider timeout: later calls get their own automation object. The old one is not disposed, because the
    /// stuck call may still be inside it.
    /// </summary>
    public void ResetAutomation() => _automation = NewAutomation();

    /// <summary>Off only in tests that compare both ways.</summary>
    internal bool UseCache { get; init; } = true;

    /// <summary>
    /// What the walk reads of each child, fetched together with the list of children instead of one call for each property.
    /// <c>IsPassword</c> and the text of a field are left out on purpose: the cache may report a failed read as "not
    /// supported", and a password field would then look like a plain one. Both are read live.
    /// </summary>
    private CacheRequest CreateCacheRequest()
    {
        var cr = new CacheRequest
        {
            AutomationElementMode = AutomationElementMode.Full, // actions use the elements later, without the cache
            TreeScope = TreeScope.Element,
            // The same as UIA uses without a cache. FlaUI's default also returns elements that are not controls. "Is a control"
            // instead of "is not a non-control" would silently leave out a child that cannot say.
            TreeFilter = new NotCondition(new PropertyCondition(Automation.PropertyLibrary.Element.IsControlElement, false))
        };

        cr.Add(Automation.PropertyLibrary.Element.BoundingRectangle);
        cr.Add(Automation.PropertyLibrary.Element.Name);
        cr.Add(Automation.PropertyLibrary.Element.AutomationId);
        cr.Add(Automation.PropertyLibrary.Element.ControlType);
        cr.Add(Automation.PropertyLibrary.Element.ClassName);
        cr.Add(Automation.PropertyLibrary.Element.IsEnabled);
        cr.Add(Automation.PropertyLibrary.Element.HasKeyboardFocus);
        cr.Add(Automation.PropertyLibrary.Element.IsOffscreen);
        cr.Add(Automation.PropertyLibrary.Element.NativeWindowHandle);

        cr.Add(Automation.PatternLibrary.InvokePattern);
        cr.Add(Automation.PatternLibrary.ValuePattern);
        cr.Add(Automation.PatternLibrary.TogglePattern);
        cr.Add(Automation.PatternLibrary.SelectionPattern);
        cr.Add(Automation.PatternLibrary.SelectionItemPattern);
        cr.Add(Automation.PatternLibrary.ExpandCollapsePattern);
        cr.Add(Automation.PatternLibrary.ScrollPattern);
        cr.Add(Automation.PatternLibrary.RangeValuePattern);
        cr.Add(Automation.PatternLibrary.TextPattern);

        cr.Add(Automation.PropertyLibrary.RangeValue.Value);
        cr.Add(Automation.PropertyLibrary.RangeValue.Minimum);
        cr.Add(Automation.PropertyLibrary.RangeValue.Maximum);
        cr.Add(Automation.PropertyLibrary.RangeValue.SmallChange);
        cr.Add(Automation.PropertyLibrary.RangeValue.IsReadOnly);
        cr.Add(Automation.PropertyLibrary.Toggle.ToggleState);
        cr.Add(Automation.PropertyLibrary.SelectionItem.IsSelected);
        cr.Add(Automation.PropertyLibrary.ExpandCollapse.ExpandCollapseState);

        return cr;
    }

    /// <summary>Attaching to an open window timed out. Attaching does not act, so there is no <c>outcomeUnknown</c>.</summary>
    internal static ToolException NotAnswering(nint handle) =>
        new(ErrorCodes.Timeout,
            "The window is open, but its application did not answer UI Automation. It may be busy, hung or crashed: check relatedWindows for a dialog or an error report.",
            RelatedWindows.Explain(handle));

    public SnapshotEnvelope Build(
        SnapshotSession session,
        nint handle,
        string scope,
        string detail,
        bool includeOffscreen,
        string? rootRef = null,
        int maxDepth = DefaultMaxDepth)
    {
        if (handle == 0)
            throw new ToolException(ErrorCodes.InvalidArgument, "handle must be a non-zero HWND integer.");

        AutomationElement root;
        if (!string.IsNullOrEmpty(rootRef))
        {
            var (wIdx, _) = RefFormat.Parse(rootRef);
            var snapId = session.GetCurrentSnapshotId(wIdx);
            var entry = session.RefTable.Resolve(rootRef, snapId);
            // The refs of this snapshot count as elements of `handle`. The check for protected windows looks at that window too.
            if (entry.Hwnd != handle)
                throw new ToolException(ErrorCodes.InvalidArgument, $"rootRef {rootRef} belongs to window {entry.Hwnd}, not to handle {handle}. Pass that window as handle.");
            root = entry.Element;
        }
        else
        {
            try
            {
                root = Attach(Automation, handle);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (!NativeMethods.IsWindow(handle))
                    throw new ToolException(ErrorCodes.WindowGone, "Window handle is no longer valid.");
                if (ex is TimeoutException)
                    throw NotAnswering(handle);
                throw new ToolException(ErrorCodes.WindowGone, $"Could not attach to window: {ex.Message}", RelatedWindows.Explain(handle));
            }

            if (scope == "focused-control")
            {
                var focused = Focused(Automation);
                if (focused is not null)
                {
                    EnsureInWindow(TopWindowOf(focused), handle);
                    root = focused;
                }
            }
        }

        var windowIndex = session.RegisterWindow(handle);
        var snapshotId = Guid.NewGuid();
        session.SetSnapshotId(windowIndex, snapshotId);

        var elementIndex = 0;
        var tree = WalkElement(root, windowIndex, ref elementIndex, snapshotId, handle, detail, includeOffscreen, 0, maxDepth, session);

        NativeMethods.GetWindowThreadProcessId(handle, out var pid);

        return new SnapshotEnvelope
        {
            SnapshotId = snapshotId.ToString(),
            Handle = (int)handle,
            Title = WindowEnumerator.GetWindowTitle(handle),
            ProcessName = GetProcessName((int)pid),
            Timestamp = DateTime.UtcNow.ToString("O"),
            Tree = tree
        };
    }

    /// <param name="window">The top-level window with the focus; 0 when that cannot be read.</param>
    private static void EnsureInWindow(nint window, nint handle)
    {
        var root = NativeMethods.GetAncestor(handle, NativeMethods.GA_ROOT) is var top && top != 0 ? top : handle;
        if (window != root)
            throw new ToolException(ErrorCodes.FocusFailed, window == 0
                ? $"Could not tell which window has the keyboard focus, so there is no focused control for {handle}."
                : $"The keyboard focus is in window {window}, not in {handle}. Call focus_window first, or pass that window as handle.");
    }

    /// <summary>
    /// The children of an element. Below a classic combo box with an open list, UI Automation goes on to every other window on
    /// the desktop: these are left out. Windows Forms of today's .NET leaves out the list itself: it is added.
    /// </summary>
    private static AutomationElement[] OwnChildren(AutomationElement element)
    {
        var children = element.FindAllChildren();
        nint box;
        // Live for the root of a walk, which has nothing in the cache, and for a box, because the cache may report a failed read as "none".
        using (TryGetControlType(element) is null or ControlType.ComboBox ? CacheRequest.ForceNoCache() : null)
            box = element.Properties.NativeWindowHandle.ValueOrDefault;
        if (!ClassicControl.IsBox(box))
            return children;
        // Also when the list does not show: it may have closed since the children were read.
        var list = ClassicControl.OpenListOf(box);
        var own = children.Select(child => (Element: child, Window: WindowOf(child)))
            .Where(c => c.Window is { } window && (window == 0 || window == list || NativeMethods.GetAncestor(window, NativeMethods.GA_ROOT) != window)).ToList();
        if (list != 0 && !own.Exists(c => c.Window == list))
            own.Add((element.Automation.FromHandle(list), list));
        return [.. own.Select(c => c.Element)];
    }

    /// <summary>0 for an element that is no window of its own, null when it has vanished.</summary>
    private static nint? WindowOf(AutomationElement element)
    {
        if (element.Properties.NativeWindowHandle.ValueOrDefault is var window && window != 0)
            return window;
        try
        {
            using var live = CacheRequest.ForceNoCache(); // the cache may report a failed read as "none"
            return element.Properties.NativeWindowHandle.ValueOrDefault;
        }
        catch (Exception ex) when (HasVanished(ex))
        {
            return null;
        }
    }

    private static bool HasVanished(Exception error) =>
        error is FlaUI.Core.Exceptions.ElementNotAvailableException || (error.InnerException ?? error).HResult == unchecked((int)0x80040201); // UIA_E_ELEMENTNOTAVAILABLE

    /// <summary>The first element below the root with this name or AutomationId.</summary>
    /// <param name="whole">Null has to mean that there is none: an element that vanishes meanwhile, and may have been replaced, is an error.</param>
    internal AutomationElement? FindNamed(nint window, AutomationElement root, string target, bool whole = false)
    {
        var condition = Automation.ConditionFactory;
        return Search(window, () => root.FindFirstDescendant(condition.ByName(target).Or(condition.ByAutomationId(target))),
            () => FirstBelow(root, e => e.Properties.Name.ValueOrDefault == target || e.Properties.AutomationId.ValueOrDefault == target, whole));
    }

    /// <param name="match">May get the name and the like from the cache. It has to ask for anything else live.</param>
    internal AutomationElement? FindFirst(nint window, AutomationElement root, Func<AutomationElement, bool> match) =>
        Search(window, () => root.FindAllDescendants().FirstOrDefault(match), () => FirstBelow(root, match));

    /// <summary>With an open list, the search of UI Automation can go on to other windows, see <see cref="OwnChildren"/>.</summary>
    private static AutomationElement? Search(nint window, Func<AutomationElement?> search, Func<AutomationElement?> walk)
    {
        if (ClassicControl.HasOpenList(window))
            return walk();
        var found = search();
        return ClassicControl.HasOpenList(window) ? walk() : found; // opened meanwhile
    }

    internal AutomationElement? FirstBelow(AutomationElement root, Func<AutomationElement, bool> match, bool whole = false)
    {
        using var cache = UseCache ? CreateCacheRequest().Activate() : null;
        return FirstBelow(root, match, whole, 0);
    }

    private AutomationElement? FirstBelow(AutomationElement element, Func<AutomationElement, bool> match, bool whole, int depth)
    {
        UiaCall.ThrowIfAbandoned();
        if (depth > MaxSearchDepth)
            throw new InvalidOperationException("The elements of the window go on without an end.");
        AutomationElement[] children;
        try
        {
            children = ReadChildren(element);
        }
        catch (Exception ex) when (!whole && depth > 0 && HasVanished(ex))
        {
            return null;
        }

        foreach (var child in children)
            if ((match(child) ? child : FirstBelow(child, match, whole, depth + 1)) is { } found)
                return found;
        return null;
    }

    internal UemNode WalkElement(
        AutomationElement element,
        int windowIndex,
        ref int elementIndex,
        Guid snapshotId,
        nint hwnd,
        string detail,
        bool includeOffscreen,
        int depth,
        int maxDepth,
        SnapshotSession session,
        bool inSnapshot = true)
    {
        elementIndex++;
        var refValue = session.AllocateElementRef(windowIndex);
        var patterns = GetSupportedPatterns(element);
        var bbox = TryGetBbox(element);

        string? value = null;
        try
        {
            value = ReadValue(element);
        }
        catch
        {
            // Value may be unavailable.
        }

        var isOffscreen = TryGetIsOffscreen(element);
        var states = new List<string>();
        if (isOffscreen)
            states.Add("offscreen");
        try
        {
            if (element.Properties.HasKeyboardFocus.TryGetValue(out var hasFocus) && hasFocus)
                states.Add("focused");
        }
        catch { }

        var children = new List<UemNode>();
        if (depth < maxDepth)
        {
            // Only below the root: that one may come from an earlier snapshot and would bring its old values along.
            using var cache = depth == 0 && UseCache ? CreateCacheRequest().Activate() : null;
            var incomplete = false;
            AutomationElement[] rawChildren = [];
            try
            {
                rawChildren = ReadChildren(element);
            }
            catch
            {
                incomplete = true;
            }

            foreach (var child in rawChildren)
            {
                // Outside the try, which would swallow it and go on with the next child of a slow application.
                UiaCall.ThrowIfAbandoned();
                try
                {
                    if (!includeOffscreen && TryGetIsOffscreen(child))
                        continue;

                    var include = ShouldIncludeNode(child, detail, includeOffscreen);
                    incomplete |= include is null;
                    if (include != true)
                        continue;

                    if (ShouldHoist(child))
                    {
                        var visibleChildren = ReadChildren(child)
                            .Where(c => includeOffscreen || !TryGetIsOffscreen(c))
                            .Select(c => (Element: c, Include: ShouldIncludeNode(c, detail, includeOffscreen)))
                            .Where(c => c.Include != false)
                            .ToList();

                        // With an unread one among them the container stays, and its own walk marks it.
                        if (visibleChildren is [{ Include: true }])
                        {
                            children.Add(WalkElement(visibleChildren[0].Element, windowIndex, ref elementIndex, snapshotId, hwnd, detail, includeOffscreen, depth + 1, maxDepth, session));
                            continue;
                        }
                    }

                    children.Add(WalkElement(child, windowIndex, ref elementIndex, snapshotId, hwnd, detail, includeOffscreen, depth + 1, maxDepth, session));
                }
                catch
                {
                    // Skip children that fail UIA property queries (transient Explorer/Notepad nodes).
                    incomplete = true;
                }
            }

            if (incomplete)
                states.Add("incomplete");
        }
        else
        {
            states.Add("truncated");
        }

        UiaCall.ThrowIfAbandoned();
        var node = CreateNode(refValue, element, value, patterns, states, children, includeEnabledWhenFalse: !TryGetIsEnabled(element));

        session.RefTable.Add(new RefEntry
        {
            Ref = refValue,
            Hwnd = hwnd,
            Element = element,
            Bbox = bbox,
            Source = "uia",
            Patterns = patterns,
            SnapshotId = snapshotId,
            Node = node,
            InSnapshot = inSnapshot
        });

        return node;
    }

    private static UemNode CreateNode(
        string refValue,
        AutomationElement element,
        string? value,
        List<string> patterns,
        List<string> states,
        List<UemNode> children,
        bool includeEnabledWhenFalse)
    {
        if (string.IsNullOrEmpty(value))
            value = ReadRangeValue(element);
        var patternValues = ReadPatternValues(element);
        // The question costs a call to the application, so it is asked only when there is something to protect.
        if ((value is not null || patternValues is not null) && IsProtected(element))
            (value, patternValues) = (null, null);

        var node = new UemNode
        {
            Ref = refValue,
            Source = "uia",
            Role = TryGetControlType(element)?.ToString() ?? "Unknown",
            Name = NullIfEmpty(TryGetName(element)),
            AutomationId = NullIfEmpty(TryGetAutomationId(element)),
            ClassName = NullIfEmpty(TryGetClassName(element)),
            Value = value,
            PatternValues = patternValues,
            Enabled = includeEnabledWhenFalse ? false : null,
            States = states.Count > 0 ? states : null,
            Patterns = patterns.Count > 0 ? patterns : null,
            Children = children.Count > 0 ? children : null
        };

        return node;
    }

    public UemNode ReadProperties(RefEntry entry)
    {
        var element = entry.Element;
        var states = new List<string>();
        if (TryGetIsOffscreen(element)) states.Add("offscreen");
        try
        {
            if (element.Properties.HasKeyboardFocus.TryGetValue(out var focused) && focused) states.Add("focused");
        }
        catch { }

        string? value = null;
        try
        {
            value = ReadValue(element);
        }
        catch { }

        return CreateNode(entry.Ref, element, value, GetSupportedPatterns(element), states, [], !TryGetIsEnabled(element));
    }

    public UemNode RegisterElement(SnapshotSession session, nint handle, AutomationElement element)
    {
        var windowIndex = session.RegisterWindow(handle);
        var snapshotId = session.GetCurrentSnapshotId(windowIndex) ?? session.SetSnapshotId(windowIndex, Guid.NewGuid());
        var index = 0;
        return WalkElement(element, windowIndex, ref index, snapshotId, handle, "control", true, 0, 0, session, inSnapshot: false);
    }

    /// <summary>Whether the content of the element must not be given out. Always a live read. Throws when the element cannot be read.</summary>
    internal static bool IsPassword(AutomationElement element)
    {
        using var live = CacheRequest.ForceNoCache();
        return element.Properties.IsPassword.TryGetValue(out var protectedContent) && protectedContent;
    }

    /// <summary>The text of a field, read live. Null when it has none or is protected; its text is then not even read.</summary>
    private static string? ReadValue(AutomationElement element)
    {
        if (!element.Patterns.Value.IsSupported || IsProtected(element))
            return null;
        using var live = CacheRequest.ForceNoCache();
        return element.Patterns.Value.Pattern.Value.Value;
    }

    /// <summary>True as well when the element does not say, for example because it has just vanished: its value is then left out.</summary>
    internal static bool IsProtected(AutomationElement element)
    {
        try
        {
            return IsPassword(element);
        }
        catch
        {
            return true;
        }
    }

    public static double? SanitizeDouble(double val) => double.IsFinite(val) ? val : null;

    private static Bbox TryGetBbox(AutomationElement element)
    {
        try
        {
            var rect = element.BoundingRectangle;
            return Bbox.FromRectangle(rect.Left, rect.Top, rect.Right, rect.Bottom);
        }
        catch
        {
            return new Bbox(0, 0, 0, 0);
        }
    }

    private static string? ReadRangeValue(AutomationElement element)
    {
        try
        {
            if (!element.Patterns.RangeValue.IsSupported) return null;
            var val = element.Patterns.RangeValue.Pattern.Value.Value;
            return double.IsFinite(val) ? val.ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
        }
        catch
        {
            return null;
        }
    }

    private static Dictionary<string, object?>? ReadPatternValues(AutomationElement element)
    {
        var values = new Dictionary<string, object?>();
        try
        {
            if (element.Patterns.RangeValue.IsSupported)
            {
                var range = element.Patterns.RangeValue.Pattern;
                values["rangeValue"] = new
                {
                    value = SanitizeDouble(range.Value.Value),
                    minimum = SanitizeDouble(range.Minimum.Value),
                    maximum = SanitizeDouble(range.Maximum.Value),
                    smallChange = SanitizeDouble(range.SmallChange.Value),
                    readOnly = range.IsReadOnly.Value
                };
            }
        }
        catch { }

        try
        {
            if (element.Patterns.Toggle.IsSupported)
                values["toggle"] = element.Patterns.Toggle.Pattern.ToggleState.Value.ToString();
        }
        catch { }

        try
        {
            if (element.Patterns.SelectionItem.IsSupported)
                values["selected"] = element.Patterns.SelectionItem.Pattern.IsSelected.Value;
        }
        catch { }

        try
        {
            if (element.Patterns.ExpandCollapse.IsSupported)
                values["expandCollapse"] = element.Patterns.ExpandCollapse.Pattern.ExpandCollapseState.Value.ToString();
        }
        catch { }

        return values.Count == 0 ? null : values;
    }

    /// <summary>Null when the element has nothing of its own to show and its children could not be read.</summary>
    private bool? ShouldIncludeNode(AutomationElement element, string detail, bool includeOffscreen)
    {
        UiaCall.ThrowIfAbandoned();
        try
        {
            if (!includeOffscreen && TryGetIsOffscreen(element))
                return false;

            var controlType = TryGetControlType(element);
            if (controlType is not null && InteractiveTypes.Contains(controlType.Value))
                return true;

            if (HasInteractionPattern(element))
                return true;

            var name = TryGetName(element);
            var automationId = TryGetAutomationId(element);
            if (!string.IsNullOrEmpty(name) || !string.IsNullOrEmpty(automationId))
                return true;

            if (detail == "content")
                return true;

            bool? found = false;
            foreach (var child in ReadChildren(element))
            {
                switch (ShouldIncludeNode(child, detail, includeOffscreen))
                {
                    case true:
                        return true;
                    case null:
                        found = null;
                        break;
                }
            }

            return found;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    private static bool ShouldHoist(AutomationElement element)
    {
        var controlType = TryGetControlType(element);
        if (controlType != ControlType.Pane && controlType != ControlType.Group)
            return false;

        if (!string.IsNullOrEmpty(TryGetName(element)) || !string.IsNullOrEmpty(TryGetAutomationId(element)))
            return false;

        return !HasInteractionPattern(element);
    }

    private static bool HasInteractionPattern(AutomationElement element)
    {
        try
        {
            return element.Patterns.Invoke.IsSupported ||
                   element.Patterns.Value.IsSupported ||
                   element.Patterns.Toggle.IsSupported ||
                   element.Patterns.Selection.IsSupported ||
                   element.Patterns.SelectionItem.IsSupported ||
                   element.Patterns.ExpandCollapse.IsSupported ||
                   element.Patterns.Scroll.IsSupported ||
                   element.Patterns.RangeValue.IsSupported;
        }
        catch
        {
            return false;
        }
    }

    private static List<string> GetSupportedPatterns(AutomationElement element)
    {
        var patterns = new List<string>();
        try { if (element.Patterns.Invoke.IsSupported) patterns.Add("Invoke"); } catch { }
        try { if (element.Patterns.Value.IsSupported) patterns.Add("Value"); } catch { }
        try { if (element.Patterns.Toggle.IsSupported) patterns.Add("Toggle"); } catch { }
        try { if (element.Patterns.Selection.IsSupported) patterns.Add("Selection"); } catch { }
        try { if (element.Patterns.SelectionItem.IsSupported) patterns.Add("SelectionItem"); } catch { }
        try { if (element.Patterns.ExpandCollapse.IsSupported) patterns.Add("ExpandCollapse"); } catch { }
        try { if (element.Patterns.Scroll.IsSupported) patterns.Add("Scroll"); } catch { }
        try { if (element.Patterns.RangeValue.IsSupported) patterns.Add("RangeValue"); } catch { }
        try { if (element.Patterns.Text.IsSupported) patterns.Add("Text"); } catch { }
        return patterns;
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

    private static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;

    private static string TryGetName(AutomationElement element) => TryGetString(() => element.Name);

    private static string TryGetAutomationId(AutomationElement element) => TryGetString(() => element.AutomationId);

    private static string TryGetClassName(AutomationElement element) => TryGetString(() => element.ClassName);

    private static bool TryGetIsEnabled(AutomationElement element)
    {
        try
        {
            return element.Properties.IsEnabled.IsSupported && element.IsEnabled;
        }
        catch
        {
            return true;
        }
    }

    private static ControlType? TryGetControlType(AutomationElement element)
    {
        try
        {
            return element.ControlType;
        }
        catch
        {
            return null;
        }
    }

    private static string TryGetString(Func<string> getter)
    {
        try
        {
            return getter() ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static bool TryGetIsOffscreen(AutomationElement element)
    {
        try
        {
            return element.Properties.IsOffscreen.IsSupported && element.IsOffscreen;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        var automation = _automation;
        if (automation.IsValueCreated) automation.Value.Dispose();
    }
}
