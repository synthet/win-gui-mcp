using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using WinGuiMcp.Common;

namespace WinGuiMcp.Platform;

/// <summary>
/// Writes to a drop-down list, a combo box or a multi-line text field of Windows itself, also inside Windows Forms. The
/// ValuePattern changes what these show, but the application is not told and may go on with the old value. This sends the
/// messages of a user's choice or of typing instead. No keyboard messages, and nothing for any other control.
/// </summary>
internal sealed class ClassicControl
{
    /// <summary>The time for all messages together. After a dialog has used it up, each further one still gets a little.</summary>
    private const int BudgetMs = 5000, LeastMs = 1000;
    private const int MaxCompareMs = 2000;
    private const int GwlStyle = -16, GwlId = -12;
    private const uint GaParent = 1;

    private readonly nint _window;
    private readonly bool _forms;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private string _text;
    private int? _number; // of the item, when the caller means this one and not the first with its name
    private int? _count; // of the items, when only this can show that the item has moved
    private nint _edit;
    private bool _hasNames, _editable, _takesText;

    private ClassicControl(nint window, bool forms, string text) => (_window, _forms, _text) = (window, forms, text);

    /// <summary>
    /// Null for every control that is not one of these, or that this way does not suit. Changes nothing. Focus the control
    /// first: some applications fill a list only then.
    /// </summary>
    /// <exception cref="ToolException">The list has no such item.</exception>
    /// <exception cref="TimeoutException">The application does not answer.</exception>
    public static ClassicControl? For(AutomationElement element, string text)
    {
        var window = element.Properties.NativeWindowHandle.ValueOrDefault;
        if (window == 0)
            return null;
        // The text field inside a combo box belongs to the box: the application hears only from the box.
        var parent = NativeMethods.GetAncestor(window, GaParent);
        if (IsClass(window, "EDIT", out _) && IsClass(parent, "COMBOBOX", out _))
            window = parent;
        if (!NativeMethods.IsWindowEnabled(window) || !NativeMethods.IsWindowEnabled(NativeMethods.GetAncestor(window, NativeMethods.GA_ROOT)))
            return null; // messages would reach it all the same

        if (IsClass(window, "COMBOBOX", out var forms))
            return new ClassicControl(window, forms, text) is var box && box.IsUsableList() ? box : null;
        if (IsClass(window, "EDIT", out forms))
            return new ClassicControl(window, forms, WithWindowsLineBreaks(text)) is var field && field.IsUsableField() ? field : null;
        return null;
    }

    /// <summary>The window of the list that this item is in, when it is the list of a drop-down list or combo box; else 0.</summary>
    public static nint ListOf(AutomationElement item)
    {
        if (item.Properties.ControlType.ValueOrDefault != ControlType.ListItem)
            return 0;
        var list = item.Parent?.Properties.NativeWindowHandle.ValueOrDefault ?? 0;
        return IsClass(list, "ComboLBox", out _) ? list : 0;
    }

    /// <summary>The window of the list of this box while it shows; 0 for any other window.</summary>
    public static nint OpenListOf(nint box)
    {
        var info = new NativeMethods.COMBOBOXINFO { cbSize = Marshal.SizeOf<NativeMethods.COMBOBOXINFO>() };
        return IsBox(box) && NativeMethods.GetComboBoxInfo(box, ref info) && NativeMethods.IsWindowVisible(info.hwndList) ? info.hwndList : 0;
    }

    /// <summary>Also a box whose class an application has given a name of its own, as VB6 and Delphi do.</summary>
    public static bool IsBox(nint window)
    {
        if (IsClass(window, "COMBOBOX", out _))
            return true;
        Span<char> type = stackalloc char[256];
        return window != 0 && type[..(int)NativeMethods.RealGetWindowClassW(window, type, (uint)type.Length)].Equals("COMBOBOX", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Whether the application of this window shows the list of any box. Asks Windows only, not the application.</summary>
    public static bool HasOpenList(nint window)
    {
        NativeMethods.GetWindowThreadProcessId(window, out var process);
        for (nint list = 0; (list = NativeMethods.FindWindowExW(0, list, "ComboLBox", null)) != 0;)
        {
            NativeMethods.GetWindowThreadProcessId(list, out var owner);
            if (owner == process && NativeMethods.IsWindowVisible(list))
                return true;
        }
        return false;
    }

    /// <summary>The drop-down list or combo box that this window is the list of; 0 for any other window.</summary>
    public static nint BoxOf(nint list)
    {
        if (!IsClass(list, "ComboLBox", out _))
            return 0;
        // The list is a window of its own and does not name its box.
        nint box = 0;
        var thread = NativeMethods.GetWindowThreadProcessId(list, out var process);
        var info = new NativeMethods.COMBOBOXINFO { cbSize = Marshal.SizeOf<NativeMethods.COMBOBOXINFO>() };
        Search(ownWindows: true);
        if (box == 0)
            Search(ownWindows: false); // the box can be in a window inside one of another application
        return box;

        void Search(bool ownWindows) => NativeMethods.EnumWindows((window, _) =>
        {
            NativeMethods.GetWindowThreadProcessId(window, out var owner);
            if (owner == process == ownWindows)
                NativeMethods.EnumChildWindows(window, (child, _) =>
                {
                    if (NativeMethods.GetWindowThreadProcessId(child, out uint _) == thread && IsBox(child)
                        && NativeMethods.GetComboBoxInfo(child, ref info) && info.hwndList == list)
                        box = child;
                    return box == 0;
                }, 0);
            return box == 0;
        }, 0);
    }

    /// <summary>
    /// To choose exactly this item of the box, also when another one has the same name. UI Automation cannot: it only
    /// highlights the item in the open list. Changes nothing.
    /// </summary>
    /// <exception cref="ToolException">The box is disabled, or the item is not in its list.</exception>
    /// <exception cref="TimeoutException">The application does not answer.</exception>
    public static ClassicControl ForItem(nint box, AutomationElement item)
    {
        if (!NativeMethods.IsWindowEnabled(box) || !NativeMethods.IsWindowEnabled(NativeMethods.GetAncestor(box, NativeMethods.GA_ROOT)))
            throw new ToolException(ErrorCodes.ElementNotEnabled, "The list is disabled. A dialog of the application may be open.");
        IsClass(box, "COMBOBOX", out var forms);
        var control = new ClassicControl(box, forms, "");
        try
        {
            control.ReadStyle();
            var number = control.NumberOf(item);
            if (number < 0)
                throw new ToolException(ErrorCodes.InvalidState, "The item was not found in its list. Nothing was changed. Take a new snapshot.");
            control._number = number;
            control._text = (control._hasNames ? control.ItemText(number) : null) ?? "";
            control._takesText = control._edit != 0 && control._hasNames && control.TakesText();
            return control;
        }
        catch (Win32Exception ex)
        {
            throw new ToolException(ErrorCodes.InvalidState, $"The list did not say what is in it (error {ex.NativeErrorCode}). Nothing was changed.");
        }
    }

    /// <summary>By name when only one item has it, else by its place in the list.</summary>
    private int NumberOf(AutomationElement item)
    {
        var name = item.Properties.Name.ValueOrDefault?.Trim() ?? "";
        var count = (int)Send(_window, CB_GETCOUNT, 0, 0);
        var same = new List<int>();
        var clock = Stopwatch.StartNew();
        for (var i = 0; _hasNames && name.Length > 0 && i < count; i++)
        {
            if (ItemText(i)?.Trim() == name)
                same.Add(i);
            if (clock.ElapsedMilliseconds > MaxCompareMs)
                throw new TimeoutException("The application did not name the items of its list in time.");
        }
        if (same.Count == 1)
            return same[0];

        _count = count; // the name does not show whether the item is still at its place later
        var items = item.Parent?.FindAllChildren(c => c.ByControlType(ControlType.ListItem)) ?? [];
        var place = Array.FindIndex(items, i => i.Equals(item));
        return items.Length == count && (same.Count == 0 || same.Contains(place)) ? place : -1;
    }

    /// <exception cref="ToolException">The control did not take the change. Something else may have changed.</exception>
    /// <exception cref="TimeoutException">The application stopped answering, and may have got the change.</exception>
    public void Write()
    {
        _clock.Restart();
        try
        {
            if (_edit == _window)
                ReplaceText();
            else
                Choose();
        }
        catch (Win32Exception ex)
        {
            throw NotTaken(ErrorCodes.InvalidState, $"The control did not take the change (error {ex.NativeErrorCode}).");
        }
    }

    private void Choose()
    {
        // An open list puts the old choice back when it closes.
        if (Send(_window, CB_GETDROPPEDSTATE, 0, 0) != 0)
            Act(_window, CB_SHOWDROPDOWN, 0, 0);
        // Each of these steps can make the application change the items, so the number of an item holds only until the next one.
        var item = FindItem();
        if (_takesText && (item < 0 ? _number is null : _forms)) // without it, Windows Forms raises no TextChanged for a listed item
        {
            ReplaceText();
            item = item < 0 ? item : FindItem();
            if (item < 0 && _number is null)
                return; // the text is there
        }
        if (item < 0)
            throw NotTaken(ErrorCodes.InvalidArgument, "The application changed the list meanwhile, and the item is no longer there.");

        UiaCall.ThrowIfAbandoned();
        if (Send(_window, CB_SETCURSEL, item, 0) != item)
            throw NotTaken(ErrorCodes.InvalidState, "The list did not take the item.");
        try
        {
            Notify(_window, CBN_SELENDOK);
            Notify(_window, CBN_SELCHANGE);
        }
        catch (Win32Exception) when (!NativeMethods.IsWindow(_window))
        {
            // The application has closed it because of the choice.
        }
    }

    private static ToolException NotTaken(string code, string message) => new ToolException(code, message + " Look at the window before you repeat it.").AfterActing();

    /// <summary>False when the box cannot be used this way: its items have no text, or its field does not take this text.</summary>
    private bool IsUsableList()
    {
        ReadStyle();
        if (!_hasNames)
            return false;
        var found = FindItem() >= 0;
        if (!_editable)
            return found ? true : throw new ToolException(ErrorCodes.InvalidArgument,
                "The list has no item with this name. Nothing was changed. Expand it and take a snapshot to see its items.");
        _takesText = _edit != 0 && TakesText();
        return _takesText || (found && !_forms);
    }

    private void ReadStyle()
    {
        var style = NativeMethods.GetWindowLongW(_window, GwlStyle);
        _hasNames = (style & (CBS_OWNERDRAWFIXED | CBS_OWNERDRAWVARIABLE)) == 0 || (style & CBS_HASSTRINGS) != 0;
        _editable = (style & CBS_TYPE) != CBS_DROPDOWNLIST;
        _edit = _editable ? NativeMethods.FindWindowExW(_window, 0, "Edit", null) : 0;
    }

    private bool IsUsableField()
    {
        _edit = _window;
        // A single-line field tells the application by itself.
        return (NativeMethods.GetWindowLongW(_window, GwlStyle) & ES_MULTILINE) != 0 && TakesText();
    }

    /// <summary>Not for read-only fields and passwords. Text over the limit would be cut off without an error.</summary>
    private bool TakesText() =>
        (NativeMethods.GetWindowLongW(_edit, GwlStyle) & (ES_READONLY | ES_PASSWORD)) == 0
        && Send(_edit, EM_GETLIMITTEXT, 0, 0) is var limit && (limit < 0 || _text.Length <= limit); // negative: no limit

    /// <summary>
    /// The number of the first item with this name, or -1. Upper and lower case do not matter, nor do spaces around the name,
    /// because UI Automation can show it without them. Windows itself does not find an empty name.
    /// </summary>
    private unsafe int FindItem()
    {
        if (_number is { } number)
            return (_count is null || Send(_window, CB_GETCOUNT, 0, 0) == _count) && (!_hasNames || (ItemText(number) ?? "") == _text) ? number : -1;
        fixed (char* text = _text)
            if ((int)Send(_window, CB_FINDSTRINGEXACT, -1, (nint)text) is >= 0 and var exact)
                return exact;
        var name = _text.Trim();
        if (_editable && name.Length == 0)
            return -1; // empties the field
        var count = (int)Send(_window, CB_GETCOUNT, 0, 0);
        var clock = Stopwatch.StartNew();
        for (var item = 0; item < count; item++)
        {
            if (string.Equals(ItemText(item)?.Trim(), name, StringComparison.InvariantCultureIgnoreCase))
                return item;
            // Thousands of items in a busy application. A box with a text field takes the name as text.
            if (clock.ElapsedMilliseconds > MaxCompareMs)
                return _editable ? -1 : throw new TimeoutException("The application did not name the items of its list in time.");
        }
        return -1;
    }

    private unsafe string? ItemText(int item)
    {
        var length = (int)Send(_window, CB_GETLBTEXTLEN, item, 0);
        if (length is < 0 or > 10_000)
            return null;
        var buffer = new char[length + 100]; // the list can change in between
        fixed (char* text = buffer)
            length = (int)Send(_window, CB_GETLBTEXT, item, (nint)text);
        return length < 0 ? null : new string(buffer, 0, Math.Min(length, buffer.Length));
    }

    /// <summary>Replaces all text, as typing over it does.</summary>
    private unsafe void ReplaceText()
    {
        var style = NativeMethods.GetWindowLongW(_edit, GwlStyle);
        fixed (char* text = _text)
        {
            if ((style & ((style & ES_MULTILINE) != 0 ? ES_AUTOVSCROLL : ES_AUTOHSCROLL)) != 0)
            {
                Act(_edit, EM_SETSEL, 0, -1);
                Act(_edit, EM_REPLACESEL, 1, (nint)text);
                return;
            }
            // A field that does not scroll takes only what a user could type: what fits into it. This has no such limit.
            Act(_edit, WM_SETTEXT, 0, (nint)text);
        }
        Act(_edit, EM_SETMODIFY, 1, 0);
        Notify(_edit, EN_CHANGE);
    }

    /// <summary>Tells the window around the control what has happened to the control.</summary>
    private void Notify(nint control, int code) =>
        Act(NativeMethods.GetAncestor(control, GaParent), WM_COMMAND, (code << 16) | (NativeMethods.GetWindowLongW(control, GwlId) & 0xFFFF), control);

    /// <summary>
    /// Changes something. An application that does not return from it, but answers, has got it: it shows a dialog, for example.
    /// </summary>
    private nint Act(nint window, uint message, nint wParam, nint lParam)
    {
        UiaCall.ThrowIfAbandoned();
        try
        {
            return Send(window, message, wParam, lParam);
        }
        catch (TimeoutException) when (NativeMethods.SendMessageTimeoutW(_window, NativeMethods.WM_NULL, 0, 0, 0, 500, out _) != 0)
        {
            return 0;
        }
    }

    private nint Send(nint window, uint message, nint wParam, nint lParam)
    {
        var left = Math.Max(BudgetMs - _clock.ElapsedMilliseconds, LeastMs);
        if (NativeMethods.SendMessageTimeoutW(window, message, wParam, lParam, SMTO_ABORTIFHUNG, (uint)left, out var result) != 0)
            return result;
        var error = Marshal.GetLastPInvokeError();
        if (error is 0 or ErrorTimeout)
            throw new TimeoutException("The application did not answer in time.");
        throw new Win32Exception(error);
    }

    private static bool IsClass(nint window, string type, out bool forms)
    {
        Span<char> buffer = stackalloc char[256];
        var name = window == 0 ? "" : new string(buffer[..NativeMethods.GetClassNameW(window, buffer, buffer.Length)]);
        forms = name.StartsWith("WindowsForms", StringComparison.OrdinalIgnoreCase) && name.Contains($".{type}.", StringComparison.OrdinalIgnoreCase);
        return forms || name.Equals(type, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A multi-line field shows a line break only for both characters.</summary>
    internal static string WithWindowsLineBreaks(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\r\n");

    private const int CBS_TYPE = 3, CBS_DROPDOWNLIST = 3, CBS_OWNERDRAWFIXED = 0x10, CBS_OWNERDRAWVARIABLE = 0x20, CBS_HASSTRINGS = 0x200;
    private const int ES_MULTILINE = 0x4, ES_PASSWORD = 0x20, ES_AUTOVSCROLL = 0x40, ES_AUTOHSCROLL = 0x80, ES_READONLY = 0x800, EN_CHANGE = 0x300;
    private const uint WM_SETTEXT = 0xC, EM_SETSEL = 0xB1, EM_SETMODIFY = 0xB9, EM_REPLACESEL = 0xC2, EM_GETLIMITTEXT = 0xD5, WM_COMMAND = 0x111;
    private const uint CB_GETCOUNT = 0x146, CB_GETLBTEXT = 0x148, CB_GETLBTEXTLEN = 0x149, CB_SETCURSEL = 0x14E, CB_SHOWDROPDOWN = 0x14F, CB_GETDROPPEDSTATE = 0x157, CB_FINDSTRINGEXACT = 0x158;
    private const int CBN_SELCHANGE = 1, CBN_SELENDOK = 9, ErrorTimeout = 1460;
    private const uint SMTO_ABORTIFHUNG = 2;
}
