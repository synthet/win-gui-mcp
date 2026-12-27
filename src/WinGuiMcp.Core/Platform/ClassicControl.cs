using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using FlaUI.Core.AutomationElements;
using WinGuiMcp.Common;

namespace WinGuiMcp.Platform;

/// <summary>
/// Writes to a drop-down list, a combo box or a multi-line text field of Windows itself, also inside Windows Forms. The
/// ValuePattern changes what these show, but the application is not told and may go on with the old value. This sends the
/// messages of a user's choice or of typing instead. No keyboard messages, and nothing for any other control.
/// </summary>
internal sealed class ClassicControl
{
    private const uint BudgetMs = 5000;
    private const int GwlStyle = -16, GwlId = -12;
    private const uint GaParent = 1;

    private readonly nint _window;
    private readonly bool _forms;
    private readonly string _text;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private nint _edit;
    private bool _editable;
    private int _item = -1;

    private ClassicControl(nint window, bool forms, string text) => (_window, _forms, _text) = (window, forms, text);

    /// <summary>Null for every control that is not one of these, or that this way does not suit. Changes nothing.</summary>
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
            return new ClassicControl(window, forms, text) is var box && box.FindItem() ? box : null;
        if (IsClass(window, "EDIT", out forms))
            return new ClassicControl(window, forms, WithWindowsLineBreaks(text)) is var field && field.IsWritableField() ? field : null;
        return null;
    }

    /// <exception cref="TimeoutException">The application stopped answering, and may have got the change.</exception>
    public void Write()
    {
        if (_edit == _window)
        {
            Replace(last: true);
            return;
        }

        // An open list puts the old choice back when it closes.
        if (Send(_window, CB_GETDROPPEDSTATE, 0, 0) != 0)
            Act(_window, CB_SHOWDROPDOWN, 0, 0);
        if (_item >= 0 && _editable && _forms)
        {
            Replace(last: false); // otherwise Windows Forms raises no TextChanged. The application may change the items then
            _item = Find(CB_FINDSTRINGEXACT, -1, _text) is >= 0 and var again ? again : _item;
        }
        if (_item < 0)
        {
            Replace(last: true);
            return;
        }
        if (Act(_window, CB_SETCURSEL, _item, 0) != _item)
            throw new InvalidOperationException("The list did not take the item.");
        var id = NativeMethods.GetWindowLongW(_window, GwlId) & 0xFFFF;
        var owner = NativeMethods.GetAncestor(_window, GaParent);
        Act(owner, WM_COMMAND, (CBN_SELENDOK << 16) | id, _window);
        Act(owner, WM_COMMAND, (CBN_SELCHANGE << 16) | id, _window, last: true);
    }

    /// <summary>False when the box cannot be used this way: its items have no text, or the text is too long for it.</summary>
    private bool FindItem()
    {
        var style = NativeMethods.GetWindowLongW(_window, GwlStyle);
        if ((style & (CBS_OWNERDRAWFIXED | CBS_OWNERDRAWVARIABLE)) != 0 && (style & CBS_HASSTRINGS) == 0)
            return false;
        _editable = (style & CBS_TYPE) != CBS_DROPDOWNLIST;
        _item = Find(CB_FINDSTRINGEXACT, -1, _text);
        if (_item < 0)
            _item = FindWithSpaces();
        if (!_editable)
            return _item >= 0 ? true : throw new ToolException(ErrorCodes.InvalidArgument,
                "The list has no item with this name. Nothing was changed. Expand it and take a snapshot to see its items.");
        if (_item >= 0 && !_forms)
            return true;
        _edit = NativeMethods.FindWindowExW(_window, 0, "Edit", null);
        return _edit != 0 && IsWritable(_edit) && Fits(_edit);
    }

    /// <summary>UI Automation can show a name without the spaces around it, so "beta" also means "beta ".</summary>
    private int FindWithSpaces()
    {
        if (_text.Trim().Length == 0)
            return -1;
        for (var item = Find(CB_FINDSTRING, -1, _text); item >= 0;)
        {
            if (string.Equals(ItemText(item)?.Trim(), _text.Trim(), StringComparison.InvariantCultureIgnoreCase))
                return item;
            var next = Find(CB_FINDSTRING, item, _text);
            if (next <= item)
                return -1; // the search starts again at the top
            item = next;
        }
        return -1;
    }

    private bool IsWritableField()
    {
        _edit = _window;
        // A single-line field tells the application by itself.
        return (NativeMethods.GetWindowLongW(_window, GwlStyle) & ES_MULTILINE) != 0 && IsWritable(_window) && Fits(_window);
    }

    private static bool IsWritable(nint edit) => (NativeMethods.GetWindowLongW(edit, GwlStyle) & (ES_READONLY | ES_PASSWORD)) == 0;

    /// <summary>Longer text would be cut off without an error.</summary>
    private bool Fits(nint edit) => _text.Length <= Send(edit, EM_GETLIMITTEXT, 0, 0);

    /// <summary>Replaces all text, as typing over it does.</summary>
    private unsafe void Replace(bool last)
    {
        Act(_edit, EM_SETSEL, 0, -1);
        fixed (char* text = _text)
            Act(_edit, EM_REPLACESEL, 1, (nint)text, last);
    }

    private unsafe int Find(uint message, int after, string name)
    {
        fixed (char* text = name)
            return (int)Send(_window, message, after, (nint)text);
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

    /// <summary>Changes something.</summary>
    /// <param name="last">Nothing follows, so an application that is still busy with it, but answers, has got it: it may show a dialog.</param>
    private nint Act(nint window, uint message, nint wParam, nint lParam, bool last = false)
    {
        UiaCall.ThrowIfAbandoned();
        try
        {
            return Send(window, message, wParam, lParam);
        }
        catch (TimeoutException) when (last && NativeMethods.SendMessageTimeoutW(_window, NativeMethods.WM_NULL, 0, 0, 0, 500, out _) != 0)
        {
            return 0;
        }
    }

    private nint Send(nint window, uint message, nint wParam, nint lParam)
    {
        var left = BudgetMs - Math.Min(_clock.ElapsedMilliseconds, BudgetMs - 1);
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
    private const int ES_MULTILINE = 0x4, ES_PASSWORD = 0x20, ES_READONLY = 0x800;
    private const uint EM_SETSEL = 0xB1, EM_REPLACESEL = 0xC2, EM_GETLIMITTEXT = 0xD5, WM_COMMAND = 0x111;
    private const uint CB_GETLBTEXT = 0x148, CB_GETLBTEXTLEN = 0x149, CB_FINDSTRING = 0x14C, CB_SETCURSEL = 0x14E, CB_SHOWDROPDOWN = 0x14F, CB_GETDROPPEDSTATE = 0x157, CB_FINDSTRINGEXACT = 0x158;
    private const int CBN_SELCHANGE = 1, CBN_SELENDOK = 9, ErrorTimeout = 1460;
    private const uint SMTO_ABORTIFHUNG = 2;
}
