using System.Runtime.InteropServices;
using FlaUI.Core.AutomationElements;
using WinGuiMcp.Action;
using WinGuiMcp.Common;
using WinGuiMcp.Perception;
using WinGuiMcp.Platform;
using WinGuiMcp.Session;
using TargetWindow = WinGuiMcp.Tests.CursorOverlayWindowTests.TargetWindow;

namespace WinGuiMcp.Tests;

/// <summary>
/// wgui-ge6wv with real windows and the real window order: small topmost windows that never take the focus, at the same
/// place. SendInput is replaced, so nothing is clicked. Not at the same time as other tests, which open windows too.
/// </summary>
[Collection("CursorOverlayWindow")]
public sealed class CoveredElementWindowTests
{
    private int _sent;

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // such as a dialog of the application
    public void AClick_IsRefusedWhileAnotherWindowCoversTheElement(bool ownedByTheTarget) => Run(uia =>
    {
        using var target = new TargetWindow();
        var entry = Entry(target.Handle, uia.Automation.FromHandle(target.Handle));

        using (var cover = new TargetWindow(title: "WinGuiMcp cover", owner: ownedByTheTarget ? target.Handle : 0))
        {
            var ex = Assert.Throws<ToolException>(() => Executor().Click(entry, "right", 1));

            Assert.Equal(ErrorCodes.VisibilityMismatch, ex.Error.Code);
            Assert.Contains("WinGuiMcp cover", ex.Message);
            var related = Assert.IsAssignableFrom<IEnumerable<NearbyWindow>>(ex.Error.Details!["relatedWindows"]);
            Assert.Contains(related, w => w.Handle == cover.Handle && w.CoversTarget);
            Assert.Equal(0, _sent);
        }

        Executor().Click(entry, "right", 1);
        Assert.Equal(3, _sent); // move, button down, button up
    });

    /// <summary>An open drop-down list is a window of its own, and its items have none.</summary>
    [Fact]
    public void AnItemOfAListInItsOwnWindow_IsClicked() => Run(uia =>
    {
        using var target = new TargetWindow();
        using var list = new TargetWindow("LISTBOX");
        SendMessageW(list.Handle, 0x0180 /* LB_ADDSTRING */, 0, "item");
        var item = uia.Automation.FromHandle(list.Handle).FindFirstChild();
        Assert.NotNull(item);
        Assert.Equal("item", item.Name);
        Assert.Equal(list.Handle, PatternExecutor.ContainingWindow(item));
        var box = item.BoundingRectangle;
        Assert.True(PatternExecutor.ShowsElementAt(Entry(target.Handle, item), list.Handle, box.X + box.Width / 2, box.Y + box.Height / 2));

        Executor().Click(Entry(target.Handle, item), "right", 1);
        Assert.Equal(3, _sent);
    });

    /// <summary>The items of a WPF list are not under its window in the UIA tree, but under the main window.</summary>
    [Fact]
    public void AnItemOfAnOpenWpfDropDown_IsClicked() => Run(uia =>
    {
        using var app = new WpfTestWindow();
        var item = WpfItem(uia, app);
        Assert.Equal(app.Handle, PatternExecutor.ContainingWindow(item)); // why the window alone does not tell

        Executor().Click(Entry(app.Handle, item), "right", 1);
        Assert.Equal(3, _sent);
    });

    /// <summary>The list belongs to the window, but a click meant for the window would land on an item.</summary>
    [Fact]
    public void AWindowUnderItsOwnDropDown_IsNotClicked() => Run(uia =>
    {
        using var app = new WpfTestWindow();
        WpfItem(uia, app);

        var ex = Assert.Throws<ToolException>(() => Executor().Click(Entry(app.Handle, uia.Automation.FromHandle(app.Handle)), "right", 1));

        Assert.Equal(ErrorCodes.VisibilityMismatch, ex.Error.Code);
        Assert.Equal(0, _sent);
    });

    /// <summary>What is around the box, or the box itself, is not in the list, although the UIA tree leads from an item to it.</summary>
    [Theory]
    [InlineData("panel", false)]
    [InlineData("box", true)]
    public void WhatADropDownCovers_IsNotClicked(string covered, bool listOverTheBox) => Run(uia =>
    {
        using var app = new WpfTestWindow(listOverTheBox: listOverTheBox);
        WpfItem(uia, app);
        var find = uia.Automation.ConditionFactory;
        var main = uia.Automation.FromHandle(app.Handle);
        // As a snapshot does: after that the text of an item leads to the item under the main window, not to the one in the popup.
        main.FindAllDescendants();
        uia.Automation.TreeWalkerFactory.GetRawViewWalker().GetFirstChild(main.FindFirstDescendant(find.ByName("item 1")));
        var element = main.FindFirstDescendant(covered == "panel" ? find.ByName("panel") : find.ByControlType(FlaUI.Core.Definitions.ControlType.ComboBox));
        Assert.NotEqual(app.Handle, TopAt(element!));

        var ex = Assert.Throws<ToolException>(() => Executor().Click(Entry(app.Handle, element!), "right", 1));

        Assert.Equal(ErrorCodes.VisibilityMismatch, ex.Error.Code);
        Assert.Equal(0, _sent);
    });

    /// <summary>Only a drop-down shows the element a second time. A dialog has a button of its own.</summary>
    [Fact]
    public void AButtonUnderADialogWithTheSameButton_IsNotClicked() => Run(uia =>
    {
        using var app = new WpfTestWindow(dialog: true);
        // Not by name alone: WPF names a window after its content, and the dialog is a child of the main window.
        var ok = uia.Automation.ConditionFactory.ByControlType(FlaUI.Core.Definitions.ControlType.Button).And(uia.Automation.ConditionFactory.ByName("OK"));
        AutomationElement? button = null;
        var seen = "";
        Assert.True(SpinWait.SpinUntil(() =>
        {
            button = uia.Automation.FromHandle(app.Handle).FindFirstChild(ok);
            var twin = uia.Automation.FromHandle(app.Dialog).FindFirstChild(ok);
            seen = $"main {app.Handle}: {button?.BoundingRectangle}, dialog {app.Dialog}: {twin?.BoundingRectangle}, on top: {(button is null ? 0 : TopAt(button))}, "
                + $"children: {string.Join(" | ", uia.Automation.FromHandle(app.Handle).FindAllChildren().Select(c => $"{c.Properties.ControlType.ValueOrDefault} '{c.Properties.Name.ValueOrDefault}'"))}";
            return button is not null && twin is not null && button.BoundingRectangle == twin.BoundingRectangle && TopAt(button) == app.Dialog;
        }, TimeSpan.FromSeconds(5)), $"The dialog did not cover the button. {seen}");
        Assert.Equal(app.Handle, PatternExecutor.ContainingWindow(button!));

        var ex = Assert.Throws<ToolException>(() => Executor().Click(Entry(app.Handle, button!), "right", 1));

        Assert.Equal(ErrorCodes.VisibilityMismatch, ex.Error.Code);
        Assert.Contains("WinGuiMcp dialog", ex.Message);
        Assert.Equal(0, _sent);
    });

    private static nint TopAt(AutomationElement element)
    {
        var box = element.BoundingRectangle;
        return NativeMethods.GetAncestor(NativeMethods.WindowFromPoint(new NativeMethods.POINT { X = box.X + box.Width / 2, Y = box.Y + box.Height / 2 }), NativeMethods.GA_ROOT);
    }

    /// <summary>An item near the centre of the window, once the list is on the screen.</summary>
    private static AutomationElement WpfItem(UiaSnapshotBuilder uia, WpfTestWindow app)
    {
        for (var i = 0; i < 100; i++)
        {
            var item = uia.Automation.FromHandle(app.Handle).FindFirstDescendant(uia.Automation.ConditionFactory.ByName("item 3"));
            if (item is not null && item.BoundingRectangle is { IsEmpty: false })
            {
                var top = TopAt(item);
                NativeMethods.GetWindowThreadProcessId(top, out var pid);
                if (top != app.Handle && pid == Environment.ProcessId)
                    return item;
            }
            Thread.Sleep(50);
        }
        throw new InvalidOperationException("The drop-down list did not open.");
    }

    private static void Run(Action<UiaSnapshotBuilder> test)
    {
        var context = SetThreadDpiAwarenessContext(-4);
        try
        {
            using var uia = new UiaSnapshotBuilder();
            test(uia);
        }
        finally
        {
            SetThreadDpiAwarenessContext(context);
        }
    }

    private PatternExecutor Executor() => new(new InputSimulator(events => { _sent++; return (uint)events.Length; }), new WindowEnumerator()) { BringToFront = _ => { } };

    private static RefEntry Entry(nint window, AutomationElement element)
    {
        var box = element.BoundingRectangle;
        return new RefEntry
        {
            Ref = "w1e1", Hwnd = window, Bbox = new Bbox(box.X, box.Y, box.Width, box.Height), Source = "uia", Patterns = [],
            SnapshotId = Guid.NewGuid(), Element = element, Node = new UemNode { Ref = "w1e1", Source = "uia", Role = "Text" }
        };
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint SendMessageW(nint hwnd, uint message, nint w, string l);
    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);
}
