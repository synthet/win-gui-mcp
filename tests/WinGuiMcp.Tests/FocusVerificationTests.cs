using WinGuiMcp.Common;
using WinGuiMcp.Platform;

namespace WinGuiMcp.Tests;

/// <summary>wgui-0vgx7 (ADR-0002 B1): focus is verified, re-checked after a switch, and the foreground window is named.</summary>
public class FocusVerificationTests
{
    private const nint Target = 0x1000;
    private const nint Thief = 0x2000;

    private static Func<nint> Sequence(params nint[] values)
    {
        var i = 0;
        return () => values[Math.Min(i++, values.Length - 1)];
    }

    [Fact]
    public void AlreadyForeground_NoSwitch_NoSettleWait()
    {
        var slept = 0;
        var fg = WindowEnumerator.VerifyForeground(Target, switched: false, Sequence(Target), ms => slept += ms);
        Assert.Equal(Target, fg);
        Assert.Equal(0, slept);
    }

    [Fact]
    public void Switched_StaysForeground_RecheckedAfter100ms()
    {
        var slept = 0;
        var fg = WindowEnumerator.VerifyForeground(Target, switched: true, Sequence(Target, Target), ms => slept += ms);
        Assert.Equal(Target, fg);
        Assert.Equal(WindowEnumerator.SettleRecheckMs, slept);
        Assert.Equal(100, WindowEnumerator.SettleRecheckMs);
    }

    [Fact]
    public void Switched_StolenWithinSettle_FailsNamingTheThief()
    {
        var ex = Assert.Throws<ToolException>(() =>
            WindowEnumerator.VerifyForeground(Target, switched: true, Sequence(Target, Thief), _ => { }));
        Assert.Equal(ErrorCodes.FocusFailed, ex.Error.Code);
        Assert.Equal((int)Thief, ex.Error.Details!["foregroundHwnd"]);
        Assert.True(ex.Error.Details.ContainsKey("foregroundTitle"));
    }

    [Fact]
    public void NeverForeground_FailsNamingTheForegroundWindow()
    {
        var ex = Assert.Throws<ToolException>(() =>
            WindowEnumerator.VerifyForeground(Target, switched: true, Sequence(Thief), _ => { }));
        Assert.Equal(ErrorCodes.FocusFailed, ex.Error.Code);
        Assert.Equal((int)Thief, ex.Error.Details!["foregroundHwnd"]);
    }
}
