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

        Executor().Click(Entry(target.Handle, item), "right", 1);
        Assert.Equal(3, _sent);
    });

    /// <summary>The items of a WPF list are not under its window in the UIA tree, but under the main window.</summary>
    [Fact]
    public void AnItemOfAnOpenWpfDropDown_IsClicked() => Run(uia =>
    {
        using var app = new WpfDropDown();
        var item = WpfItem(uia, app);
        Assert.Equal(app.Handle, PatternExecutor.ContainingWindow(item)); // why the window alone does not tell

        // TEMPORARY: removed before the review.
        var b = item.BoundingRectangle;
        var pt = new System.Drawing.Point(b.X + b.Width / 2, b.Y + b.Height / 2);
        var topw = NativeMethods.GetAncestor(NativeMethods.WindowFromPoint(new NativeMethods.POINT { X = pt.X, Y = pt.Y }), NativeMethods.GA_ROOT);
        NativeMethods.GetWindowRect(topw, out var tr);
        var trace = new System.Text.StringBuilder($"main={app.Handle} top={topw} {tr.Left},{tr.Top} {tr.Width}x{tr.Height} item={b} pid={item.Properties.ProcessId.ValueOrDefault}/{Environment.ProcessId} rid={string.Join('.', item.Properties.RuntimeId.ValueOrDefault ?? [])}\n");
        void Chain(string name, AutomationElement? e)
        {
            var w = uia.Automation.TreeWalkerFactory.GetRawViewWalker();
            for (var i = 0; e is not null && i < 15; i++, e = w.GetParent(e))
                trace.AppendLine($"{name}{i}: {e.Properties.ControlType.ValueOrDefault} '{e.Properties.Name.ValueOrDefault}' cls={e.Properties.ClassName.ValueOrDefault} h={e.Properties.NativeWindowHandle.ValueOrDefault} rid={string.Join('.', e.Properties.RuntimeId.ValueOrDefault ?? [])} box={e.Properties.BoundingRectangle.ValueOrDefault} same={uia.Automation.Compare(e, item)}");
        }
        try { Chain("item", item); Chain("point", uia.Automation.FromPoint(pt)); Chain("popup", uia.Automation.FromHandle(topw)); } catch (Exception ex) { trace.AppendLine(ex.ToString()); }
        try { Executor().Click(Entry(app.Handle, item), "right", 1); }
        catch (ToolException ex) { Assert.Fail(ex.Message + "\n" + trace); }
        Assert.Equal(3, _sent);
    });

    /// <summary>The list belongs to the window, but a click meant for the window would land on an item.</summary>
    [Fact]
    public void AWindowUnderItsOwnDropDown_IsNotClicked() => Run(uia =>
    {
        using var app = new WpfDropDown();
        WpfItem(uia, app);

        var ex = Assert.Throws<ToolException>(() => Executor().Click(Entry(app.Handle, uia.Automation.FromHandle(app.Handle)), "right", 1));

        Assert.Equal(ErrorCodes.VisibilityMismatch, ex.Error.Code);
        Assert.Equal(0, _sent);
    });

    /// <summary>An item near the centre of the window, once the list is on the screen.</summary>
    private static AutomationElement WpfItem(UiaSnapshotBuilder uia, WpfDropDown app)
    {
        for (var i = 0; i < 100; i++)
        {
            var item = uia.Automation.FromHandle(app.Handle).FindFirstDescendant(uia.Automation.ConditionFactory.ByName("item 3"));
            if (item is not null && item.BoundingRectangle is { IsEmpty: false } box)
            {
                var top = NativeMethods.GetAncestor(NativeMethods.WindowFromPoint(new NativeMethods.POINT { X = box.X + box.Width / 2, Y = box.Y + box.Height / 2 }), NativeMethods.GA_ROOT);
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

    private PatternExecutor Executor() => new(new InputSimulator(_ => { _sent++; return 1; }), new WindowEnumerator()) { BringToFront = _ => { } };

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
