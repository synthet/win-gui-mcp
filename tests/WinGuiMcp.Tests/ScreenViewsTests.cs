using WinGuiMcp.Capture;
using WinGuiMcp.Platform;

namespace WinGuiMcp.Tests;

/// <summary>ADR-0004: which clicks at a point from a screenshot are still sent. The windows are made up.</summary>
public sealed class ScreenViewsTests
{
    private const int X = 150, Y = 150;

    private static readonly ScreenRect Screen = new(0, 0, 1000, 800);
    private static readonly SeenWindow Desktop = Window(1, 0, 0, 1000, 800);
    private static readonly SeenWindow Main = Window(2, 100, 100, 400, 300);
    private static readonly SeenWindow MainMoved = Window(2, 140, 100, 400, 300);
    private static readonly SeenWindow MainAway = Window(2, 600, 400, 400, 300);
    private static readonly SeenWindow Dialog = Window(3, 120, 120, 100, 100);
    private static readonly SeenWindow Other = Window(4, 90, 90, 300, 300);

    private readonly HashSet<nint> _gone = [];
    private IReadOnlyList<SeenWindow>? _now = [];
    private readonly ScreenViews _views;

    public ScreenViewsTests() => _views = new ScreenViews { ReadWindows = () => _now, IsGone = w => _gone.Contains(w.Handle) };

    private static SeenWindow Window(int handle, int x, int y, int width, int height, uint process = 7) => new(handle, process, new ScreenRect(x, y, width, height));

    /// <summary>A screenshot of the window itself.</summary>
    private void SawWindow(SeenWindow window) => _views.Add(new ScreenView(window.Position, [window]));

    /// <summary>A copy of the desktop, with the desktop itself at the bottom.</summary>
    private void SawScreen(params SeenWindow[] topmostFirst) => SawPart(Screen, topmostFirst);

    private void SawPart(ScreenRect area, params SeenWindow[] topmostFirst) => _views.Add(new ScreenView(area, [.. topmostFirst, Desktop]));

    private void Now(params SeenWindow[] topmostFirst) => _now = [.. topmostFirst, Desktop];

    private string? Reason(SeenWindow hit, SeenWindow? wanted = null) => _views.Check(X, Y, hit.Handle, wanted?.Handle)?.Reason;

    [Fact]
    public void WithoutAScreenshotOfThePoint_NothingIsCompared()
    {
        Now(Main);
        Assert.Null(Reason(Main));
        SawWindow(MainAway);
        SawPart(new ScreenRect(500, 500, 100, 100));
        Assert.Null(Reason(Main));
        Assert.Null(Reason(Main, wanted: Main));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AWindowInItsPlace_GetsTheInput(bool screen)
    {
        if (screen) SawScreen(Main); else SawWindow(Main);
        Now(Main);
        Assert.Null(Reason(Main));
        Assert.Null(Reason(Main));
        Assert.Null(Reason(Main, wanted: Main));
    }

    [Theory]
    [InlineData(101, 100, 400, 300)]
    [InlineData(100, 99, 400, 300)]
    [InlineData(100, 100, 401, 300)]
    [InlineData(100, 100, 400, 299)]
    public void AWindowThatMovedOrChangedItsSize_IsOutdated(int x, int y, int width, int height)
    {
        var now = Window(2, x, y, width, height);
        SawWindow(Main);
        Now(now);
        Assert.Equal(new OutdatedPoint("moved", Main.Handle, Main.Position, now.Position), _views.Check(X, Y, Main.Handle, null));
        Assert.Equal("moved", Reason(Main, wanted: Main));
    }

    /// <summary>The agent's position still comes from the older one.</summary>
    [Fact]
    public void ANewerScreenshotThatDoesNotShowThePoint_ChangesNothing()
    {
        SawScreen(Main);
        SawPart(new ScreenRect(400, 300, 100, 100), MainMoved);
        Now(MainMoved);
        Assert.Equal("moved", Reason(Main));
        Assert.Equal("moved", Reason(Main, wanted: Main));

        Now(Dialog, MainMoved);
        Assert.Equal("otherWindow", Reason(Dialog));
    }

    [Fact]
    public void ADialogThatOpenedOverThePoint_GetsNothing_AlsoAfterACropOfAnotherPlace()
    {
        SawScreen(Main);
        Now(Dialog, Main);
        Assert.Equal("otherWindow", Reason(Dialog));
        SawPart(new ScreenRect(400, 300, 50, 50), Dialog, Main);
        Assert.Equal("otherWindow", Reason(Dialog));
        SawScreen(Dialog, Main);
        Assert.Null(Reason(Dialog));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnotherWindowAtThePoint_GetsNothing(bool screen)
    {
        SawScreen(Other, Main);
        if (screen) SawScreen(Main, Other); else SawWindow(Main);
        Now(Other, Main);
        Assert.Equal("otherWindow", Reason(Other)); // came to the front
        Now(Other);
        Assert.Equal("otherWindow", Reason(Other)); // Main was minimised
        Now(MainAway, Other);
        Assert.Equal("otherWindow", Reason(Other)); // Main was moved away
    }

    /// <summary>The copy of the desktop had no window of the list at the point.</summary>
    [Fact]
    public void AViewWithoutAWindowAtThePoint_IsAnotherWindow()
    {
        _views.Add(new ScreenView(Screen, [MainAway]));
        Now(Main);
        Assert.Equal("otherWindow", Reason(Main));
        Assert.Null(Reason(Main, wanted: Main));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void AfterADialog_TheWindowBehindItGetsTheInput(bool mainOnScreen, bool dialogOnScreen)
    {
        if (mainOnScreen) SawScreen(Main); else SawWindow(Main);
        if (dialogOnScreen) SawScreen(Dialog, Main); else SawWindow(Dialog);
        Now(Main);
        _gone.Add(Dialog.Handle);
        Assert.Null(Reason(Main));
    }

    [Fact]
    public void WhereOnlyAClosedWindowWasSeen_NothingIsSent()
    {
        SawScreen(Dialog, Main);
        SawWindow(Dialog);
        SawWindow(MainAway); // has nothing to do with the point
        Now(Main);
        _gone.Add(Dialog.Handle);
        Assert.Equal("closed", Reason(Main));
        Assert.Null(Reason(Main, wanted: Main));
    }

    [Fact]
    public void TheHandleOfAnotherProcess_IsAnotherWindow()
    {
        SawWindow(Main);
        Now(Main with { Process = 8 });
        _gone.Add(Main.Handle);
        Assert.Equal("closed", Reason(Main));
        Assert.Null(Reason(Main, wanted: Main));
    }

    [Fact]
    public void AnOverlayThatLetsTheClickThrough_IsPassed()
    {
        SawScreen(Other, Main);
        Now(Other, Main);
        Assert.Null(Reason(Main));
        Now(Other, MainMoved);
        Assert.Equal("moved", Reason(Main));
        Now(Main, Other);
        Assert.Equal("otherWindow", Reason(Main)); // the image showed the other one there
    }

    [Fact]
    public void WithHandle_AViewOfAnotherWindowSaysNothing()
    {
        SawWindow(Main);
        SawScreen(Other, Main);
        Now(Main, Other);
        Assert.Null(Reason(Main, wanted: Main));

        SawScreen(Other, MainMoved); // fully covered: the agent has not seen it there
        Now(MainMoved, Other);
        Assert.Equal("moved", Reason(Main, wanted: Main));
    }

    [Fact]
    public void WithHandle_AnOpenMenuThatWasSeen_GetsTheInput()
    {
        SawScreen(Main);
        SawScreen(Dialog, MainMoved);
        Now(Dialog, MainMoved);
        Assert.Null(Reason(Dialog, wanted: Main));
    }

    /// <summary>Its popup opened after the image, or has moved since.</summary>
    [Fact]
    public void WithHandle_APopupAtThePoint_GetsTheInput_WhileTheWindowIsInItsPlace()
    {
        var dialogMoved = Dialog with { Position = new(130, 120, 100, 100) };
        SawScreen(Main);
        Now(Dialog, Main);
        Assert.Null(Reason(Dialog, wanted: Main));
        SawScreen(Dialog, Main);
        Now(dialogMoved, Main);
        Assert.Null(Reason(Dialog, wanted: Main));

        Now(Dialog, MainMoved);
        _views.Clear();
        SawScreen(Main);
        Assert.Equal("moved", Reason(Dialog, wanted: Main));
    }

    /// <summary>The window behind a popup was not at the point of the image, so its old position says nothing.</summary>
    [Fact]
    public void WithHandle_AMovedPopup_DoesNotCountAsClickThrough()
    {
        SawScreen(Dialog with { Position = new(130, 120, 100, 100) }, MainMoved);
        Now(Dialog, Main);
        Assert.Null(Reason(Dialog, wanted: Main));
    }

    [Fact]
    public void AWindowThatWindowsDoesNotList_IsNotCompared()
    {
        SawScreen(Main);
        Now(Main);
        Assert.Null(Reason(Dialog));
        Now(MainMoved);
        Assert.Null(Reason(Main, wanted: Dialog));
    }

    [Theory]
    [InlineData(X, Y, true)] // the first pixel of the image
    [InlineData(X - 9, Y - 9, true)] // the last one
    [InlineData(X - 10, Y, false)]
    [InlineData(X, Y - 10, false)]
    [InlineData(X + 1, Y, false)]
    [InlineData(X, Y + 1, false)]
    public void TheEdgesOfAnImage(int left, int top, bool shown)
    {
        SawPart(new ScreenRect(left, top, 10, 10), Main);
        Now(MainMoved);
        Assert.Equal(shown ? "moved" : null, Reason(Main));
    }

    [Fact]
    public void WhenTheWindowsCannotBeRead_TheInputIsSent()
    {
        SawWindow(Main);
        _now = null;
        Assert.Null(Reason(Main));
    }

    [Fact]
    public void OnlyTheLastTwentyAreKept()
    {
        SawWindow(Main);
        for (var i = 1; i < ScreenViews.Kept; i++)
            SawWindow(MainAway);
        Now(MainMoved);
        Assert.Equal("moved", Reason(Main));
        SawWindow(MainAway);
        Assert.Null(Reason(Main));

        SawWindow(Main);
        _views.Clear();
        Assert.Null(Reason(Main));
    }

    [Fact]
    public void AViewHasTheWindowsInItsArea()
    {
        var corner = new ScreenRect(500, 400, 100, 100); // touches Main, but does not overlap it
        Assert.Equal([MainAway with { Position = new(550, 450, 10, 10) }],
            ScreenView.From(corner, [Main, MainAway with { Position = new(550, 450, 10, 10) }], [MainMoved with { Position = new(0, 0, 10, 10) }, MainAway with { Position = new(550, 450, 10, 10) }])!.Windows);
    }

    [Fact]
    public void AnImageOfWindowsThatMoved_MakesNoView()
    {
        Assert.NotNull(ScreenView.From(Screen, [Main, Other], [Main, Other]));
        Assert.Null(ScreenView.From(Screen, [Main, Other], [MainMoved, Other]));
        Assert.Null(ScreenView.From(Screen, [Main, Other], [Other, Main]));
        Assert.Null(ScreenView.From(Screen, [Main], [Dialog, Main]));
        Assert.Null(ScreenView.From(Screen, null, [Main]));
        Assert.Null(ScreenView.From(Screen, [Main], null));
        Assert.Null(ScreenView.From(Screen, [], []));
    }
}
