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
/// While the list of a classic combo box is open, UI Automation goes on from it to every other window on the desktop, as if
/// they were inside the box. Build server only: it opens windows.
/// </summary>
[Collection("CursorOverlayWindow")]
public sealed class OpenListWindowTests
{
    private const string OtherTitle = "WinGuiMcp other window";
    private static readonly string[] Boxes = ["raw list", "forms list", "raw combo", "forms combo", "renamed list"];

    private readonly SnapshotSession _session = new(new SystemClock());

    [BuildServerTheory]
    [InlineData("powershell.exe")]
    [InlineData("pwsh.exe")]
    public void ASnapshot_ShowsTheItems_AndNoOtherWindow(string host)
    {
        using var app = new ClassicApp(host);
        var tools = Tools(ProtectedWindows.None);
        foreach (var box in Boxes)
        {
            var list = app.Open(box);
            var snapshot = tools.Snapshot((int)app.Window, "window", "control", includeOffscreen: true);
            var nodes = All(snapshot.Tree).Select(n => (Node: n, _session.RefTable.Resolve(n.Ref, Guid.Parse(snapshot.SnapshotId)).Element)).ToList();
            app.Close(box);

            var windows = nodes.Select(n => (nint)n.Element.Properties.NativeWindowHandle.ValueOrDefault).ToList();
            var foreign = nodes.Where((n, i) => n.Node.ClassName is "Shell_TrayWnd" or "Progman" or "CASCADIA_HOSTING_WINDOW_CLASS" || windows.Take(i).Contains(windows[i]) && windows[i] == app.Window)
                .Select(n => n.Node.ClassName).ToList();
            Assert.True(foreign.Count == 0, $"{box}: {nodes.Count} elements, among them {string.Join(", ", foreign)}");
            Assert.Equal((box, 1), (box, windows.Count(w => w == list)));
            var parent = nodes.Single(n => n.Element.Properties.NativeWindowHandle.ValueOrDefault == app.Controls[box]).Node;
            var items = All(parent).Where(n => n.Role == "ListItem").Select(n => n.Name).ToList();
            Assert.Equal((box, "alpha, beta, item 10, item 1"), (box, string.Join(", ", items)));
        }
    }

    /// <summary>The refs of the other window belonged to this one, so the check for protected windows asked about the wrong one.</summary>
    [BuildServerFact]
    public void AProtectedWindow_IsOutOfReach()
    {
        using var other = new ClassicApp("powershell.exe", OtherTitle);
        using var app = new ClassicApp("powershell.exe");
        var tools = Tools(new ProtectedWindows(new Dictionary<nint, string> { [other.Window] = ProtectedWindows.ReasonConfigured }, [], root: h => h, processName: _ => ""));
        other.Open("raw list"); // chooses "alpha"
        other.Close("raw list");
        app.Open("raw list");

        var snapshot = tools.Snapshot((int)app.Window, "window", "control", includeOffscreen: true);
        var target = All(snapshot.Tree).FirstOrDefault(n =>
            _session.RefTable.Resolve(n.Ref, Guid.Parse(snapshot.SnapshotId)).Element.Properties.NativeWindowHandle.ValueOrDefault == other.Controls["raw list"]);
        var outcome = "not in the snapshot";
        if (target is not null)
        {
            try { tools.SetValue(target.Ref, "beta", includeSnapshot: false); outcome = "changed it"; }
            catch (ToolException ex) { outcome = ex.Error.Code; }
        }

        Assert.Equal("not in the snapshot; shows alpha", $"{outcome}; shows {ClassicApp.Shown(other.Controls["raw list"])}");
    }

    [BuildServerTheory]
    [InlineData("powershell.exe")]
    [InlineData("pwsh.exe")]
    public void AWait_LooksInThisWindowOnly(string host)
    {
        using var other = new ClassicApp(host, OtherTitle);
        using var app = new ClassicApp(host);
        var tools = Tools(ProtectedWindows.None);
        var results = new List<string>();
        var expected = new List<string>();
        foreach (var box in Boxes)
        {
            app.Open(box);
            foreach (var (condition, target, found) in new[]
                     {
                         ("element-exists", OtherTitle, false), ("element-exists", OtherTitle[..^3], false), ("value-equals", OtherTitle, false),
                         ("element-gone", OtherTitle, true), ("element-exists", "beta", true), ("value-equals", "beta", true), ("element-gone", "beta", false)
                     })
            {
                string outcome;
                try { tools.WaitFor((int)app.Window, condition, target, 0); outcome = "met"; }
                catch (ToolException ex) { outcome = ex.Error.Code; }
                results.Add($"{box}, {condition} {target}: {outcome}");
                expected.Add($"{box}, {condition} {target}: {(found ? "met" : ErrorCodes.Timeout)}");
            }
            app.Close(box);
        }
        Assert.Equal(string.Join("\n", expected), string.Join("\n", results));
    }

    private ToolService Tools(ProtectedWindows protectedWindows)
    {
        var windows = new WindowEnumerator();
        var input = new InputSimulator();
        return new ToolService(_session, windows, new UiaSnapshotBuilder(), new PatternExecutor(input, windows), input, new WindowCapture(), protectedWindows: protectedWindows);
    }

    private static IEnumerable<UemNode> All(UemNode node) => (node.Children ?? []).SelectMany(All).Prepend(node);
}
