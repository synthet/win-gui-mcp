using FlaUI.Core.AutomationElements;
using FlaUI.UIA3;
using Interop.UIAutomationClient;
using WinGuiMcp.Common;
using WinGuiMcp.Perception;
using WinGuiMcp.Platform;
using WinGuiMcp.Session;
using ComStub = WinGuiMcp.Tests.RepeatedInputTests.ComStub;

namespace WinGuiMcp.Tests;

/// <summary>
/// Every ref of a snapshot is filed under the window it was asked for, and the check for protected windows asks about that
/// one. So the snapshot must not start from an element of another window. Headless: elements and windows are made up.
/// </summary>
public sealed class SnapshotRootTests : IDisposable
{
    private const int Window = 100, Other = 200;

    private readonly UIA3Automation _automation = new();
    private readonly SnapshotSession _session = new(new SystemClock());

    public SnapshotRootTests() => UiaWarmUp.Once();

    public void Dispose() => _automation.Dispose();

    private AutomationElement Element(string name) =>
        new(new UIA3FrameworkAutomationElement(_automation, ComStub.Create<IUIAutomationElement>((method, args) => method switch
        {
            "GetCurrentPattern" or "GetCachedPattern" => null,
            "GetCurrentPropertyValue" or "GetCurrentPropertyValueEx" or "GetCachedPropertyValueEx" => (int)args[0]! == 30005 ? name : _automation.NotSupportedValue,
            _ => throw new NotSupportedException(method)
        })));

    /// <param name="focusIn">The window that the focused element is in; 0 when that cannot be read.</param>
    private UiaSnapshotBuilder Builder(nint focusIn = Window, bool focus = true) => new()
    {
        Attach = (_, handle) => Element($"window {handle}"),
        ReadChildren = _ => [],
        Focused = _ => focus ? Element("focused") : null,
        TopWindowOf = _ => focusIn
    };

    private SnapshotEnvelope Take(UiaSnapshotBuilder builder, nint handle, string scope = "window", string? rootRef = null) =>
        builder.Build(_session, handle, scope, "control", includeOffscreen: true, rootRef);

    private RefEntry Resolve(string refValue) =>
        _session.RefTable.Resolve(refValue, _session.GetCurrentSnapshotId(RefFormat.Parse(refValue).WindowIndex));

    [Fact]
    public void ARootRefOfAnotherWindow_IsRefused_AndTheRefsStayValid()
    {
        using var builder = Builder();
        var own = Take(builder, Window).Tree.Ref;
        var foreign = Take(builder, Other).Tree.Ref;

        var error = Assert.Throws<ToolException>(() => Take(builder, Window, rootRef: foreign)).Error;

        Assert.Equal(ErrorCodes.InvalidArgument, error.Code);
        Assert.Contains(Other.ToString(), error.Message);
        Assert.Equal((Window, Other), (Resolve(own).Hwnd, Resolve(foreign).Hwnd));
    }

    [Fact]
    public void ARootRefOfTheSameWindow_IsTheRoot()
    {
        using var builder = Builder();

        Assert.Equal("window 100", Take(builder, Window, rootRef: Take(builder, Window).Tree.Ref).Tree.Name);
    }

    [Theory]
    [InlineData(Other)]
    [InlineData(0)]
    public void AFocusOutsideTheWindow_IsRefused_AndTheRefsStayValid(int focusIn)
    {
        using var builder = Builder(focusIn);
        var own = Take(builder, Window).Tree.Ref;

        var error = Assert.Throws<ToolException>(() => Take(builder, Window, "focused-control")).Error;

        Assert.Equal(ErrorCodes.FocusFailed, error.Code);
        Assert.Equal(Window, Resolve(own).Hwnd);
    }

    [Theory]
    [InlineData(true, "focused")]
    [InlineData(false, "window 100")]
    public void AFocusInTheWindow_IsTheRoot_AndWithoutOneTheWindowIs(bool focus, string root)
    {
        using var builder = Builder(focus: focus);

        Assert.Equal(root, Take(builder, Window, "focused-control").Tree.Name);
    }
}
