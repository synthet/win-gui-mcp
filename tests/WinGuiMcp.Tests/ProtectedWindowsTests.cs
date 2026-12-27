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

    /// <summary>wgui-y1xcw: a panel listed by its own handle, with a button in it and another one beside it.</summary>
    [Theory]
    [InlineData(0x12, true)]
    [InlineData(0x11, true)]
    [InlineData(0x13, false)]
    [InlineData(0x10, false)]
    public void AChildWindow_IsProtectedWithTheWindowsInIt(int hwnd, bool found)
    {
        var pw = new ProtectedWindows(new Dictionary<nint, string> { [0x11] = ProtectedWindows.ReasonConfigured }, [], root: _ => 0x10, processName: _ => "")
        {
            Parent = h => h switch { 0x12 => 0x11, 0x11 or 0x13 => 0x10, _ => 0 }
        };

        Assert.Equal(found ? 0x11 : 0, pw.Find(hwnd)?.Handle ?? 0);
    }

    /// <summary>wgui-9brc4: a panel of the protected process, with a button in it, inside the window of another one.</summary>
    [Theory]
    [InlineData(0x12, 0x11)]
    [InlineData(0x11, 0x11)]
    [InlineData(0x13, 0)]
    [InlineData(0x10, 0)]
    public void AWindowOfAProtectedProcess_IsProtectedInsideAnotherOne(int hwnd, int found)
    {
        var pw = new ProtectedWindows(new Dictionary<nint, string>(), ["code"], root: _ => 0x10, processName: h => h == 0x11 ? "Code" : "other")
        {
            Parent = h => h switch { 0x12 => 0x11, 0x11 or 0x13 => 0x10, _ => 0 }
        };

        Assert.Equal(found, pw.Find(hwnd)?.Handle ?? 0);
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

    // wgui-hvud3: the server reports at startup that it found no host window.

    /// <summary>Windows says process 0 for a window that has just closed, and that is not "idle".</summary>
    [Fact]
    public void AClosedWindow_HasNoProcessName() => Assert.Equal("", ProtectedWindows.ProcessNameOf(0x7FFFFFF0));

    [Fact]
    public void MatchEntries_CountsOnlyEntriesWithAnOpenWindow()
    {
        var (matched, unmatched) = ProtectedWindows.MatchEntries([0x10, 999999998], ["code", "mispelled"], h => h == 0x10,
            new HashSet<string> { "code", "notepad" });
        Assert.Equal(["16", "code"], matched);
        Assert.Equal(["999999998", "mispelled"], unmatched);
    }

    [Fact]
    public void DescribeGap_IsSilentOnlyWhenAHostWindowWasFound()
    {
        Assert.Null(ProtectedWindows.DescribeGap(hostFound: true, [], ["mispelled"]));

        var nothing = ProtectedWindows.DescribeGap(false, [], [])!;
        Assert.Contains("found no window of the terminal or IDE", nothing);
        Assert.Contains("no window is protected", nothing);
        Assert.Contains(ProtectedWindows.EnvironmentVariable, nothing);

        var stale = ProtectedWindows.DescribeGap(false, [], ["999999998", "mispelled"])!;
        Assert.Contains("no window is protected", stale);
        Assert.Contains("999999998, mispelled", stale);

        var other = ProtectedWindows.DescribeGap(false, ["code"], ["999999998"])!;
        Assert.Contains("found no window of the terminal or IDE", other);
        Assert.Contains("(code)", other);
        Assert.Contains("999999998", other);
        Assert.DoesNotContain("no window is protected", other);
    }

    [Theory]
    [InlineData("999999998")]
    [InlineData("no-such-app-hvud3")]
    public void Detect_DoesNotCountAnEntryThatMatchesNoWindow(string configured)
    {
        // Whether the test run has a host window depends on who started it.
        var p = ProtectedWindows.Detect(configured);
        Assert.Equal(p.StartupWarning is not null, p.ProtectsNothing);
        if (p.StartupWarning is { } warning)
            Assert.Contains(configured, warning);
        Assert.Equal(ProtectedWindows.Detect(null).ProtectsNothing, p.ProtectsNothing);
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
