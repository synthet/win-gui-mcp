using System.Runtime.InteropServices;
using WinGuiMcp.Action;
using WinGuiMcp.Capture;
using WinGuiMcp.Common;
using WinGuiMcp.Perception;
using WinGuiMcp.Platform;
using WinGuiMcp.Session;
using WinGuiMcp.Tools;

namespace WinGuiMcp.Tests;

/// <summary>
/// Mouse input at a point with <c>handle</c> is sent only when the point is in that window or in one of its popups.
/// Headless: the windows are never shown or focused, and SendInput is replaced, so nothing is clicked.
/// </summary>
public sealed class PointInWindowTests
{
    private int _sent;

    public static TheoryData<string> Actions => ["click", "scroll", "drag"];

    private ToolException? Run(string action, nint handle, Func<nint> top, bool withHandle = true, nint protectedWindow = 0, int clickCount = 1)
    {
        var windows = new WindowEnumerator();
        nint Under(int x, int y) => x == 5 && top() is var at && at != 0 ? at : handle; // the foreground when none is there
        var input = new InputSimulator(events => { _sent++; return (uint)events.Length; }) { WindowUnder = Under };
        var tools = new ToolService(new SnapshotSession(new SystemClock()), windows, new UiaSnapshotBuilder(),
            new PatternExecutor(input, windows) { TopWindowAt = (x, _) => x == 5 ? top() : 0 }, input, new WindowCapture(),
            protectedWindows: new ProtectedWindows(new Dictionary<nint, string> { [protectedWindow] = ProtectedWindows.ReasonHostWindow }, [], h => h, _ => ""))
        {
            Focus = _ => { },
            Foreground = () => handle,
            WindowUnder = Under
        };
        int? pinned = withHandle ? (int)handle : null;
        try
        {
            _ = action switch
            {
                "click" => tools.Click(null, 5, 5, "left", clickCount, false, handle: pinned),
                "scroll" => tools.Scroll(null, 5, 5, "down", 1, false, handle: pinned),
                _ => tools.Drag(null, 5, 5, null, 300, 300, "left", false, handle: pinned)
            };
            return null;
        }
        catch (ToolException ex)
        {
            return ex;
        }
    }

    /// <summary>A session without an input desktop refuses the input itself, which is after the check.</summary>
    private void AssertGotToTheInput(ToolException? ex) =>
        Assert.True(_sent > 0 || ex?.Error.Code == ErrorCodes.SecureDesktop, $"{ex?.Error.Code}: {ex?.Message}");

    [Theory]
    [MemberData(nameof(Actions))]
    public void AnotherWindowAtThePoint_GetsNothing(string action)
    {
        using var target = new HiddenWindow();
        using var other = new HiddenWindow();

        var ex = Run(action, target.Handle, () => other.Handle);

        Assert.Equal(ErrorCodes.VisibilityMismatch, ex?.Error.Code);
        Assert.Contains(((int)other.Handle).ToString(), ex!.Message);
        Assert.True(ex.Error.Details!.ContainsKey("relatedWindows"));
        Assert.Equal(0, _sent);
    }

    /// <summary>The advice to pass its handle would be wrong, and a scenario must stop as for any window it may not touch.</summary>
    [Theory]
    [MemberData(nameof(Actions))]
    public void AProtectedWindowAtThePoint_IsReportedAsProtected(string action)
    {
        using var target = new HiddenWindow();
        using var other = new HiddenWindow();
        Assert.Equal(ErrorCodes.TargetNotAllowed, Run(action, target.Handle, () => other.Handle, protectedWindow: other.Handle)?.Error.Code);
        Assert.Equal(0, _sent);
    }

    [Theory]
    [MemberData(nameof(Actions))]
    public void APointWithoutAWindow_GetsNothing(string action)
    {
        using var target = new HiddenWindow();
        Assert.Equal(ErrorCodes.VisibilityMismatch, Run(action, target.Handle, () => 0)?.Error.Code);
        Assert.Equal(0, _sent);
    }

    /// <summary>The end of the drag is at a point where no window is, so this also shows that only the start is checked.</summary>
    [Theory]
    [MemberData(nameof(Actions))]
    public void APointInTheWindow_GetsTheInput(string action)
    {
        using var target = new HiddenWindow();
        AssertGotToTheInput(Run(action, target.Handle, () => target.Handle));
    }

    [Theory]
    [MemberData(nameof(Actions))]
    public void WithoutHandle_ThePointIsNotTiedToAWindow(string action)
    {
        using var target = new HiddenWindow();
        using var other = new HiddenWindow();
        AssertGotToTheInput(Run(action, target.Handle, () => other.Handle, withHandle: false));
    }

    [Theory]
    [MemberData(nameof(Actions))]
    public void AWindowThatGoesAwayAtOnce_DoesNotStopTheInput(string action)
    {
        using var target = new HiddenWindow();
        using var other = new HiddenWindow();
        var looks = 0;
        AssertGotToTheInput(Run(action, target.Handle, () => ++looks == 1 ? other.Handle : target.Handle));
    }

    /// <summary>Such as an open menu.</summary>
    [Theory]
    [MemberData(nameof(Actions))]
    public void APopupOfTheWindow_GetsTheInput(string action)
    {
        using var target = new HiddenWindow();
        using var popup = new HiddenWindow(HiddenWindow.Popup, target.Handle);
        AssertGotToTheInput(Run(action, target.Handle, () => popup.Handle));
    }

    /// <summary>The first click can bring another window to the point. Nothing is protected here, so only <c>handle</c> asks for the check.</summary>
    [Theory]
    [InlineData("another window", 1, "ok, 3 sent")]
    [InlineData("another window", 2, "VisibilityMismatch, 3 sent, outcomeUnknown: True")]
    [InlineData("another window", 3, "VisibilityMismatch, 3 sent, outcomeUnknown: True")]
    [InlineData("a popup of the window", 2, "ok, 5 sent")]
    [InlineData("a protected window", 2, "TargetNotAllowed, 3 sent, outcomeUnknown: True")]
    [InlineData("another window, without handle", 2, "ok, 5 sent")]
    public void WithHandle_EveryClickMustBeInTheWindow(string comesUp, int clickCount, string expected)
    {
        using var target = new HiddenWindow();
        using var other = comesUp.StartsWith("a popup") ? new HiddenWindow(HiddenWindow.Popup, target.Handle) : new HiddenWindow();

        var ex = Run("click", target.Handle, () => _sent < 3 /* move, down, up */ ? target.Handle : other.Handle, withHandle: !comesUp.EndsWith("without handle"),
            protectedWindow: comesUp == "a protected window" ? other.Handle : 0, clickCount);

        Assert.Equal(expected, ex is null ? $"ok, {_sent} sent" : $"{ex.Error.Code}, {_sent} sent, outcomeUnknown: {ex.Error.Details?.GetValueOrDefault("outcomeUnknown")}");
        if (ex?.Error.Code == ErrorCodes.VisibilityMismatch)
            Assert.DoesNotContain("no mouse input was sent", ex.Message); // the first click was
    }

    /// <summary>1 is the target, 2 is the window at the point. The application of the target is 7.</summary>
    [Theory]
    [InlineData("owned by the target", true, 1, false, 7u)]
    [InlineData("owned by the target, shown by another process", true, 1, false, 8u)]
    [InlineData("dialog of the target", false, 1, true, 7u)]
    [InlineData("second window of the application", false, 0, true, 7u)]
    [InlineData("menu without an owner", true, 0, false, 7u)]
    [InlineData("overlay of another application", false, 0, false, 8u)]
    [InlineData("unknown application", false, 0, false, null)]
    [InlineData("taskbar", false, 0, false, 7u, "Shell_TrayWnd")]
    [InlineData("submenu", true, 3, false, 7u, "", 1)]
    [InlineData("menu of the target's dialog", false, 4, false, 7u, "", 1, true)]
    [InlineData("menu with a hidden helper as its owner", true, 4, false, 7u, "", 0, true, false)]
    [InlineData("menu of another window of the application", false, 4, false, 7u, "", 0, true)]
    // The main window of the application owns the target, a palette, and the menu that the palette opened.
    [InlineData("menu of the window that owns the target", true, 5, false, 7u)]
    [InlineData("menu of the taskbar", false, 6, false, 7u)]
    public void WhatCountsAsAPopup(string what, bool expected, int owner, bool titleBar, uint? app, string className = "",
        int ownerOfOwner = 0, bool ownerTitleBar = false, bool ownerVisible = true)
    {
        var facts = new Dictionary<nint, RelatedWindows.WindowFacts>
        {
            [1] = new(5, true, true, 7, "Main"),
            [5] = new(0, true, true, 7, "Owner"),
            [6] = new(0, true, false, 7, "Shell_TrayWnd"),
            [2] = new(owner, true, titleBar, app, className),
            [3] = new(ownerOfOwner, ownerVisible, ownerTitleBar, 7, ""),
            [4] = new(ownerOfOwner, ownerVisible, ownerTitleBar, 7, "")
        };
        Assert.True(expected == RelatedWindows.IsPopupOf(2, 1, w => facts[w]), what);
    }

    /// <summary>The same rule with what Windows says about real windows.</summary>
    [Fact]
    public void ThePopupRule_ReadsRealWindows()
    {
        using var target = new HiddenWindow();
        using var dialog = new HiddenWindow(HiddenWindow.TitleBar, target.Handle);
        using var popup = new HiddenWindow(HiddenWindow.Popup, target.Handle);
        using var free = new HiddenWindow(HiddenWindow.Popup);

        Assert.False(RelatedWindows.IsPopupOf(dialog.Handle, target.Handle));
        Assert.True(RelatedWindows.IsPopupOf(popup.Handle, target.Handle));
        Assert.True(RelatedWindows.IsPopupOf(free.Handle, target.Handle));
    }

    /// <summary>Never shown. It lives on the thread of the test.</summary>
    internal sealed class HiddenWindow(uint style = HiddenWindow.TitleBar, nint owner = 0) : IDisposable
    {
        internal const uint TitleBar = 0x00C00000, Popup = 0x80000000, Child = 0x40000000;

        public nint Handle { get; } = CreateWindowExW(0, "STATIC", "WinGuiMcp point test", style, 0, 0, 10, 10, owner, 0, 0, 0);

        public void Dispose() => DestroyWindow(Handle);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern nint CreateWindowExW(uint exStyle, string className, string title, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
        [DllImport("user32.dll")] private static extern bool DestroyWindow(nint hwnd);
    }
}
