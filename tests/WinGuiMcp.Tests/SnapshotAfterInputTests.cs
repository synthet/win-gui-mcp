using WinGuiMcp.Action;
using WinGuiMcp.Capture;
using WinGuiMcp.Common;
using WinGuiMcp.Perception;
using WinGuiMcp.Platform;
using WinGuiMcp.Session;
using WinGuiMcp.Tools;

namespace WinGuiMcp.Tests;

/// <summary>
/// includeSnapshot without a ref: the snapshot is of the window that received the input. Nothing reaches the desktop:
/// a counter replaces SendInput. The window does not exist, so the snapshot fails, and that shows it was asked for.
/// </summary>
public sealed class SnapshotAfterInputTests
{
    private const nint NoWindow = 0x7FFFFFF0;

    private static ToolService Create(Func<NativeMethods.INPUT[], uint> send, nint window)
    {
        var windows = new WindowEnumerator();
        var input = new InputSimulator(send) { Foreground = () => window };
        return new ToolService(new SnapshotSession(new SystemClock()), windows, new UiaSnapshotBuilder(),
            new PatternExecutor(input, windows) { FocusedElement = () => null }, input, new WindowCapture())
        {
            Foreground = () => window,
            WindowUnder = (_, _) => window
        };
    }

    private static object Act(ToolService tools, string tool, bool includeSnapshot) => tool switch
    {
        "hotkey" => tools.Hotkey("ctrl+a", null, includeSnapshot),
        "press_key" => tools.PressKey("Tab", null, 2, includeSnapshot),
        "type_text" => tools.TypeText("a", null, clearFirst: false, submit: false, includeSnapshot),
        "click" => tools.Click(null, 5, 5, "left", 1, includeSnapshot),
        "scroll" => tools.Scroll(null, 5, 5, "down", 1, includeSnapshot),
        _ => tools.Drag(null, 5, 5, null, 6, 6, "left", includeSnapshot)
    };

    [Theory]
    [InlineData("hotkey")]
    [InlineData("press_key")]
    [InlineData("type_text")]
    [InlineData("click")]
    [InlineData("scroll")]
    [InlineData("drag")]
    public void ASnapshotThatFailsAfterTheInput_SaysTheActionWasCarriedOut(string tool)
    {
        var sent = 0;
        var ex = Assert.Throws<ToolException>(() => Act(Create(events => { sent++; return (uint)events.Length; }, NoWindow), tool, includeSnapshot: true));

        Assert.True(sent > 0);
        Assert.Equal(ErrorCodes.WindowGone, ex.Error.Code);
        Assert.Contains("carried out", ex.Error.Message);
        Assert.True(ex.Error.Details!["outcomeUnknown"] is true);
    }

    [Theory]
    [InlineData("hotkey")]
    [InlineData("click")]
    public void WithoutIncludeSnapshot_NoneIsTaken(string tool)
    {
        var result = Assert.IsType<Dictionary<string, object?>>(Act(Create(events => (uint)events.Length, NoWindow), tool, includeSnapshot: false));
        Assert.False(result.ContainsKey("snapshotDelta"));
    }
}
