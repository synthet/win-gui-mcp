using System.Runtime.InteropServices;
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
    private static (LaunchResult? Result, int Ms) Wait(int waitMs, params (int Handle, LaunchState State)[] polls) => Wait(waitMs, false, polls);

    private static (LaunchResult? Result, int Ms) Wait(int waitMs, bool expectFrame, params (int Handle, LaunchState State)[] polls)
    {
        int now = 0, poll = -1;
        (int Handle, LaunchState State) Now() => polls[Math.Min(poll, polls.Length - 1)];
        var result = WaitForLaunchedWindow(
            () => { poll++; return Now().Handle == 0 ? null : new LaunchResult { Handle = Now().Handle, Title = "", Pid = 1 }; },
            handle => { Assert.Equal(Now().Handle, handle); return Now().State; },
            () => now, ms => now += ms, waitMs, expectFrame);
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
    public void AnAppThatRunsInAFrame_IsNotReturnedWithItsOwnWindow()
    {
        // Calculator's own window can stay on the desktop for a while before it moves into the frame.
        var own = Enumerable.Repeat((Window, Usable), 20);
        var (result, _) = Wait(10000, expectFrame: true, [.. own, (900, Frame)]);
        Assert.Equal(900, result!.Handle);
        Assert.Equal(3000, Wait(10000, expectFrame: true, (Window, Usable)).Ms); // no frame after all
    }

    [Theory]
    [InlineData("calc.exe", true)]
    [InlineData("calc", true)]
    [InlineData(@"C:\Windows\System32\CALC.EXE", true)]
    [InlineData("ms-settings:display", true)]
    [InlineData("notepad.exe", false)]
    [InlineData("calculator-tool.exe", false)]
    [InlineData("calc.xlsx", false)]
    [InlineData(null, false)]
    public void OnlyCalculatorAndSettings_RunInAFrame(string? path, bool expected) => Assert.Equal(expected, RunsInFrame(path));

    [Fact]
    public void ACloakedWindow_IsNotReady() =>
        Assert.Equal(300, Wait(10000, (Window, Usable with { IsCloaked = true }), (Window, Usable with { IsCloaked = true }), (Window, Usable)).Ms);

    [Fact]
    public void AWindowAfterASplashScreen_GetsItsOwnThreeSeconds()
    {
        var splash = Enumerable.Repeat((Window, Usable with { Focus = 0 }), 29);
        var (result, ms) = Wait(10000, [.. splash, (600, Usable with { Focus = 0 }), (600, Usable with { Focus = 0 }), (600, Usable)]);
        Assert.Equal(600, result!.Handle);
        Assert.Equal(3200, ms);
    }

    /// <summary>A wrong size makes the call fail, and every launch would then wait three seconds longer.</summary>
    [Fact]
    public void TheFocusOfTheForegroundWindow_CanBeRead()
    {
        Assert.Equal(IntPtr.Size == 8 ? 72 : 48, Marshal.SizeOf<NativeMethods.GUITHREADINFO>());
        var thread = NativeMethods.GetWindowThreadProcessId(NativeMethods.GetShellWindow(), out _);
        if (thread == 0)
            return; // no shell in this session
        var info = new NativeMethods.GUITHREADINFO { cbSize = Marshal.SizeOf<NativeMethods.GUITHREADINFO>() };
        Assert.True(NativeMethods.GetGUIThreadInfo(thread, ref info));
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
    public void ABackgroundWindow_HasHalfASecondToComeToTheFront() => Assert.Equal(500, Wait(10000, (Window, Background)).Ms);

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
