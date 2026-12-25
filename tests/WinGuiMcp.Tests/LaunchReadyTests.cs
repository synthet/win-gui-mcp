using WinGuiMcp.Platform;
using Xunit;
using static WinGuiMcp.Platform.WindowEnumerator;

namespace WinGuiMcp.Tests;

// launch_app returned Calculator's frame before the app was in it, and a new Notepad window lost the first letter.
public sealed class LaunchReadyTests
{
    private const int Window = 500, Editor = 501;

    private static readonly LaunchState Usable = new(IsRoot: true, IsCloaked: false, IsFrame: false, HoldsApp: false, IsForeground: true, Focus: Editor);
    private static readonly LaunchState Background = Usable with { IsForeground = false, Focus = 0 };
    private static readonly LaunchState Frame = new(IsRoot: true, IsCloaked: false, IsFrame: true, HoldsApp: true, IsForeground: true, Focus: 0);

    /// <summary>Runs the wait on a clock that only sleeping moves. The last state stays.</summary>
    private static (LaunchResult? Result, int Ms) Wait(int waitMs, params (int Handle, LaunchState State)[] polls)
    {
        int now = 0, poll = -1;
        (int Handle, LaunchState State) Now() => polls[Math.Min(poll, polls.Length - 1)];
        var result = WaitForLaunchedWindow(
            () => { poll++; return Now().Handle == 0 ? null : new LaunchResult { Handle = Now().Handle, Title = "", Pid = 1 }; },
            handle => { Assert.Equal(Now().Handle, handle); return Now().State; },
            () => now, ms => now += ms, waitMs);
        return (result, now);
    }

    [Fact]
    public void AReadyWindow_IsReturnedAtTheSecondCheck()
    {
        var (result, ms) = Wait(10000, (Window, Usable));
        Assert.Equal(Window, result!.Handle);
        Assert.True(result.IsNew);
        Assert.Equal(100, ms);
    }

    [Fact]
    public void AFrame_IsReturnedOnceItHoldsItsApp()
    {
        // The order seen on a real Calculator: cloaked and empty, shown but still empty, then with the app.
        var (result, ms) = Wait(10000, (Window, Frame with { IsCloaked = true, HoldsApp = false }), (Window, Frame with { HoldsApp = false }),
            (Window, Frame with { IsCloaked = true }), (Window, Frame));
        Assert.Equal(Window, result!.Handle);
        Assert.Equal(300, ms);
    }

    [Fact]
    public void AWindowThatMovesIntoAFrame_IsNotReturned()
    {
        var (result, _) = Wait(10000, (Window, Background), (Window, Background with { IsRoot = false }), (Window, Background with { IsRoot = false }), (900, Frame));
        Assert.Equal(900, result!.Handle);
    }

    [Fact]
    public void FocusThatMovesFromTheWindowToTheEditor_IsWaitedFor()
    {
        var (_, ms) = Wait(10000, (Window, Usable with { Focus = 0 }), (Window, Usable with { Focus = Window }), (Window, Usable));
        Assert.Equal(300, ms);
    }

    [Fact]
    public void AWindowThatIsAboutToComeToTheFront_IsWaitedFor()
    {
        var (_, ms) = Wait(10000, (Window, Background), (Window, Usable with { Focus = 0 }), (Window, Usable));
        Assert.Equal(300, ms);
    }

    [Fact]
    public void ABackgroundWindow_NeedsNoFocus() => Assert.Equal(100, Wait(10000, (Window, Background)).Ms);

    [Fact]
    public void AWindowThatIsReplaced_IsCheckedAgain()
    {
        var (result, ms) = Wait(10000, (Window, Usable), (600, Usable));
        Assert.Equal(600, result!.Handle);
        Assert.Equal(200, ms);
    }

    [Fact]
    public void AWindowThatNeverGetsReady_IsReturnedAfterThreeSeconds()
    {
        var (result, ms) = Wait(10000, (0, default), (Window, Usable with { Focus = 0 }));
        Assert.Equal(Window, result!.Handle);
        Assert.Equal(200 + 3000, ms);
    }

    [Fact]
    public void TheWait_NeverExceedsTheTimeOfTheCaller()
    {
        var (result, ms) = Wait(1000, (Window, Frame with { HoldsApp = false }));
        Assert.Equal(Window, result!.Handle);
        Assert.Equal(1000, ms);
    }

    [Fact]
    public void AWindowThatIsGone_IsNotReturned()
    {
        var (result, ms) = Wait(1000, (Window, Usable with { Focus = 0 }), (0, default));
        Assert.Null(result);
        Assert.InRange(ms, 1000, 1200);
    }

    [Fact]
    public void WithoutTimeToWait_NothingIsChecked() => Assert.Null(Wait(0, (Window, Usable)).Result);
}
