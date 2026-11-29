using System.Diagnostics;
using Xunit;

namespace WinGuiMcp.Tests;

// wgui-wz0uv: gate cleanup terminates only processes started after the scope was created. These tests start
// windowless ping.exe processes; they open no windows and send no input.
public sealed class LaunchedAppScopeTests
{
    private static Process StartIdle() =>
        Process.Start(new ProcessStartInfo("ping.exe", "-n 60 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false })!;

    private static void Kill(Process p)
    {
        try { if (!p.HasExited) p.Kill(); } catch (InvalidOperationException) { }
        p.Dispose();
    }

    [Fact]
    public void Process_that_existed_before_the_scope_is_not_terminated()
    {
        var before = StartIdle();
        try
        {
            Thread.Sleep(50);
            var scope = new LaunchedAppScope();
            scope.TrackPid(before.Id);
            scope.Dispose();
            Assert.False(before.HasExited);
        }
        finally { Kill(before); }
    }

    [Fact]
    public void Process_started_after_the_scope_is_terminated()
    {
        var scope = new LaunchedAppScope();
        Thread.Sleep(50);
        var after = StartIdle();
        try
        {
            scope.TrackPid(after.Id);
            scope.Dispose();
            Assert.True(after.WaitForExit(5000));
        }
        finally { Kill(after); }
    }

    [Fact]
    public void Shared_process_owner_such_as_the_test_host_is_not_terminated()
    {
        // A window the test did not open can live in this process (or the user's Notepad, or the Explorer shell):
        // the handle path asks the same question about the window's owner process.
        var created = DateTime.UtcNow;
        Assert.False(LaunchedAppScope.ShouldTerminate(Environment.ProcessId, created));
    }

    [Fact]
    public void Missing_process_is_not_terminated() =>
        Assert.False(LaunchedAppScope.ShouldTerminate(int.MaxValue - 1, DateTime.UtcNow));
}
