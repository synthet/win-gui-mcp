using FlaUI.Core.AutomationElements;
using FlaUI.UIA3;
using Interop.UIAutomationClient;
using WinGuiMcp.Action;
using WinGuiMcp.Capture;
using WinGuiMcp.Common;
using WinGuiMcp.Perception;
using WinGuiMcp.Platform;
using WinGuiMcp.Session;
using WinGuiMcp.Tools;
using ComStub = WinGuiMcp.Tests.RepeatedInputTests.ComStub;

namespace WinGuiMcp.Tests;

/// <summary>
/// wgui-b8k1u: all windows are children of the desktop window, so its snapshot would file the elements of every window under a
/// handle that is never protected. Opens no window and sends no input.
/// </summary>
public sealed class DesktopHandleTests : IDisposable
{
    private readonly UIA3Automation _automation = new();
    private readonly SnapshotSession _session = new(new SystemClock());
    private readonly UiaSnapshotBuilder _snapshots;
    private int _attached;

    public DesktopHandleTests()
    {
        UiaWarmUp.Once();
        _snapshots = new UiaSnapshotBuilder
        {
            Attach = (_, _) => { _attached++; return Element("root"); },
            ReadChildren = _ => []
        };
    }

    public void Dispose()
    {
        _snapshots.Dispose();
        _automation.Dispose();
    }

    private AutomationElement Element(string name) =>
        new(new UIA3FrameworkAutomationElement(_automation, ComStub.Create<IUIAutomationElement>((method, args) => method switch
        {
            "GetCurrentPattern" or "GetCachedPattern" => null,
            "GetCurrentPropertyValue" or "GetCurrentPropertyValueEx" or "GetCachedPropertyValueEx" => (int)args[0]! == 30005 ? name : _automation.NotSupportedValue,
            _ => throw new NotSupportedException(method)
        })));

    /// <summary>Windows also takes a handle whose upper half is 0xFFFF, so a second number names the same window.</summary>
    private static int Desktop(bool otherNumber)
    {
        var handle = (int)NativeMethods.GetDesktopWindow();
        return otherNumber ? handle | unchecked((int)0xFFFF0000) : handle;
    }

    [Theory]
    [InlineData("snapshot", false)]
    [InlineData("snapshot", true)]
    [InlineData("find_element", false)]
    [InlineData("find_element", true)]
    [InlineData("wait_for", false)]
    [InlineData("wait_for", true)]
    public async Task TheDesktop_IsNoWindow(string tool, bool otherNumber)
    {
        var desktop = Desktop(otherNumber);
        var windows = new WindowEnumerator();
        var input = new InputSimulator(events => (uint)events.Length);
        var tools = new ToolService(_session, windows, _snapshots, new PatternExecutor(input, windows), input, new WindowCapture());

        string outcome;
        try
        {
            _ = tool switch
            {
                "snapshot" => tools.Snapshot(desktop, "window", "control", includeOffscreen: false),
                "find_element" => tools.FindElement(desktop, "name", "root", 0, "exact"),
                _ => await tools.WaitForAsync(desktop, "element-gone", "wgui-b8k1u: no element has this name", 10_000)
            };
            outcome = "accepted";
        }
        catch (ToolException ex) { outcome = ex.Error.Code; }

        Assert.Equal((ErrorCodes.InvalidArgument, 0, (int?)null), (outcome, _attached, _session.TryGetWindowIndex(desktop)));
    }
}
