using WinGuiMcp.Common;
using WinGuiMcp.Platform;

namespace WinGuiMcp.Tests;

/// <summary>wgui-sl5an (ADR-0002 M6): which windows are protected and how a protected target is refused.</summary>
public class ProtectedWindowsTests
{
    private static readonly DateTime T0 = new(2026, 11, 28, 12, 0, 0, DateTimeKind.Utc);

    private static Func<int, ProtectedWindows.ProcInfo?> Table(params (int Pid, int Parent, string Name, int Session, int StartSec)[] rows)
    {
        var map = rows.ToDictionary(r => r.Pid, r => new ProtectedWindows.ProcInfo(r.Parent, r.Name, r.Session, T0.AddSeconds(r.StartSec)));
        return pid => map.TryGetValue(pid, out var p) ? p : null;
    }

    [Fact]
    public void AncestorChain_StopsAtExplorer()
    {
        var info = Table((100, 90, "WinGuiMcp", 1, 30), (90, 80, "pwsh", 1, 20), (80, 70, "WindowsTerminal", 1, 10), (70, 4, "explorer", 1, 0));
        Assert.Equal([90, 80], ProtectedWindows.AncestorChain(100, info, mySession: 1));
    }

    [Fact]
    public void AncestorChain_StopsAtAnotherSessionOrAMissingParent()
    {
        var otherSession = Table((100, 90, "WinGuiMcp", 1, 30), (90, 80, "node", 1, 20), (80, 70, "services", 0, 0));
        Assert.Equal([90], ProtectedWindows.AncestorChain(100, otherSession, mySession: 1));
        var missing = Table((100, 90, "WinGuiMcp", 1, 30), (90, 55, "node", 1, 20));
        Assert.Equal([90], ProtectedWindows.AncestorChain(100, missing, mySession: 1));
    }

    [Fact]
    public void AncestorChain_IgnoresAParentStartedAfterItsChild()
    {
        // PID 90 was reused by a process that started after WinGuiMcp: it is not the real parent
        var reused = Table((100, 90, "WinGuiMcp", 1, 30), (90, 80, "notepad", 1, 60));
        Assert.Empty(ProtectedWindows.AncestorChain(100, reused, mySession: 1));
    }

    [Fact]
    public void ParseConfigured_SplitsHandlesAndProcessNames()
    {
        var (handles, names) = ProtectedWindows.ParseConfigured(" 123, Code.exe , ,windowsterminal");
        Assert.Equal([(nint)123], handles);
        Assert.Equal(["code", "windowsterminal"], names.OrderBy(n => n));
        Assert.Empty(ProtectedWindows.ParseConfigured(null).Handles);
    }

    [Fact]
    public void Find_HostWindowsConfiguredHandlesAndProcessNames()
    {
        var pw = new ProtectedWindows(
            new Dictionary<nint, string> { [0x10] = ProtectedWindows.ReasonHostWindow, [0x40] = ProtectedWindows.ReasonConfigured },
            ["code"],
            root: h => h == 0x11 ? 0x10 : h,
            processName: h => h == 0x30 ? "Code" : "other");

        Assert.Equal(((nint)0x10, ProtectedWindows.ReasonHostWindow), pw.Find(0x11));   // child of a host window
        Assert.Equal(((nint)0x40, ProtectedWindows.ReasonConfigured), pw.Find(0x40));
        Assert.Equal(((nint)0x30, ProtectedWindows.ReasonConfigured), pw.Find(0x30));   // process name, matched at check time
        Assert.Null(pw.Find(0x20));
        Assert.True(pw.IsProtected(0x10));
        Assert.False(pw.IsProtected(0x20));
    }

    [Fact]
    public void ProtectsNothing_OnlyWithoutHostWindowsAndConfiguredEntries()
    {
        static ProtectedWindows With(Dictionary<nint, string> windows, params string[] names) => new(windows, names, h => h, _ => "");
        Assert.True(With([]).ProtectsNothing);
        Assert.False(With(new() { [0x10] = ProtectedWindows.ReasonHostWindow }).ProtectsNothing);
        Assert.False(With(new() { [0x10] = ProtectedWindows.ReasonConfigured }).ProtectsNothing);
        Assert.False(With([], "code").ProtectsNothing);
    }

    [Fact]
    public void Check_RefusesAProtectedTargetUnlessAllowSelf()
    {
        var pw = new ProtectedWindows(new Dictionary<nint, string> { [0x10] = ProtectedWindows.ReasonHostWindow }, [], root: h => h, processName: _ => "");
        var ex = Assert.Throws<ToolException>(() => pw.Check(0x10, allowSelf: false, "click"));
        Assert.Equal(ErrorCodes.TargetNotAllowed, ex.Error.Code);
        Assert.Equal(0x10, ex.Error.Details!["protectedHandle"]);
        Assert.Equal("host-window", ex.Error.Details["reason"]);
        pw.Check(0x10, allowSelf: true, "click");
        pw.Check(0x20, allowSelf: false, "click");
        ProtectedWindows.None.Check(0x10, allowSelf: false, "click");
    }
}
