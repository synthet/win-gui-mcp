using WinGuiMcp.Action;
using WinGuiMcp.Capture;
using WinGuiMcp.Common;
using WinGuiMcp.Perception;
using WinGuiMcp.Platform;
using WinGuiMcp.Session;
using WinGuiMcp.Tools;
using ClassicApp = WinGuiMcp.Tests.SetValueClassicWindowTests.ClassicApp;

namespace WinGuiMcp.Tests;

/// <summary>
/// The two ways to start a snapshot from an element: <c>rootRef</c> and the focused control. Build server only: it opens windows.
/// </summary>
[Collection("CursorOverlayWindow")]
public sealed class SnapshotRootWindowTests : IDisposable
{
    private const string Box = "raw list";

    private readonly SnapshotSession _session = new(new SystemClock());
    private readonly UiaSnapshotBuilder _snapshots = new();

    public void Dispose() => _snapshots.Dispose();

    /// <summary>The refs belonged to the window that was asked for, so the check for protected windows asked about the wrong one.</summary>
    [BuildServerTheory]
    [InlineData("rootRef", ErrorCodes.InvalidArgument)]
    [InlineData("focused-control", ErrorCodes.FocusFailed)]
    public void AProtectedWindow_IsOutOfReach(string way, string refusal)
    {
        using var other = new ClassicApp("powershell.exe", "WinGuiMcp other window");
        using var app = new ClassicApp("powershell.exe");
        var tools = Tools(new ProtectedWindows(new Dictionary<nint, string> { [other.Window] = ProtectedWindows.ReasonConfigured }, [], root: h => h, processName: _ => ""));
        other.Open(Box); // chooses "alpha"
        other.Close(Box);

        string outcome;
        try
        {
            SnapshotEnvelope snapshot;
            if (way == "rootRef")
            {
                var whole = tools.Snapshot((int)other.Window, "window", "control", includeOffscreen: true);
                var foreign = All(whole.Tree).Single(n => HandleOf(n, whole) == other.Controls[Box]).Ref;
                snapshot = tools.Snapshot((int)app.Window, "window", "control", includeOffscreen: true, foreign);
            }
            else
            {
                Focus(other);
                snapshot = tools.Snapshot((int)app.Window, "focused-control", "control", includeOffscreen: true);
            }
            tools.SetValue(snapshot.Tree.Ref, "beta", includeSnapshot: false);
            outcome = "changed it";
        }
        catch (ToolException ex) { outcome = ex.Error.Code; }

        Assert.Equal($"{refusal}; shows alpha", $"{outcome}; shows {ClassicApp.Shown(other.Controls[Box])}");
    }

    /// <summary>The list of an open box is a window of its own, but the focus stays on the box.</summary>
    [BuildServerTheory]
    [InlineData("powershell.exe")]
    [InlineData("pwsh.exe")]
    public void TheFocusedControl_IsFound_AlsoWithItsListOpen(string host)
    {
        const string List = "forms list"; // Windows Forms takes the arrow keys away from "raw list"
        using var app = new ClassicApp(host);
        var tools = Tools(ProtectedWindows.None);
        Focus(app, List);

        var closed = Focused();
        app.Open(List); // chooses "alpha"
        var open = Focused();
        tools.PressKey("Down", handle: null);
        var moved = SpinWait.SpinUntil(() => ClassicApp.Shown(app.Controls[List]) == "beta", TimeSpan.FromSeconds(5));
        var afterwards = Focused();
        app.Close(List);

        Assert.True(moved, "The key did not reach the list.");
        Assert.Equal((app.Controls[List], app.Controls[List], app.Controls[List]), (closed, open, afterwards));

        nint Focused()
        {
            var snapshot = tools.Snapshot((int)app.Window, "focused-control", "control", includeOffscreen: true);
            return HandleOf(snapshot.Tree, snapshot);
        }
    }

    private void Focus(ClassicApp app, string control = Box)
    {
        new WindowEnumerator().FocusWindow(app.Window);
        app.Element(control).Focus();
        nint now = 0;
        Assert.True(SpinWait.SpinUntil(() =>
        {
            Thread.Sleep(100);
            return _snapshots.Automation.FocusedElement() is { } focused && (now = PatternExecutor.ContainingWindow(focused)) == app.Window;
        }, TimeSpan.FromSeconds(10)), $"The focus is in window {now}, not in {app.Window}.");
    }

    private nint HandleOf(UemNode node, SnapshotEnvelope snapshot) =>
        _session.RefTable.Resolve(node.Ref, Guid.Parse(snapshot.SnapshotId)).Element.Properties.NativeWindowHandle.ValueOrDefault;

    private ToolService Tools(ProtectedWindows protectedWindows)
    {
        var windows = new WindowEnumerator();
        var input = new InputSimulator();
        return new ToolService(_session, windows, _snapshots, new PatternExecutor(input, windows), input, new WindowCapture(), protectedWindows: protectedWindows);
    }

    private static IEnumerable<UemNode> All(UemNode node) => (node.Children ?? []).SelectMany(All).Prepend(node);
}
