using System.Diagnostics;
using WinGuiMcp.Platform;
using WinGuiMcp.Scenarios;

namespace WinGuiMcp.Tests;

/// <summary>Temporary (wgui-fdbg9): lists each foreground change during the parallel tests, then fails so that CI prints it.</summary>
public sealed class ForegroundTraceTests
{
    [Fact]
    public void Trace()
    {
        var lines = new List<string>();
        var clock = Stopwatch.StartNew();
        nint last = -1;
        while (clock.ElapsedMilliseconds < 20000)
        {
            var now = NativeMethods.GetForegroundWindow();
            if (now != last)
                lines.Add($"{DateTime.UtcNow:HH:mm:ss.fff} {WindowOwnership.Describe(last = now)}");
            Thread.Sleep(2);
        }
        Assert.Fail("Foreground trace:\n" + string.Join("\n", lines));
    }
}
