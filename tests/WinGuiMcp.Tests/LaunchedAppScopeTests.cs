using System.Diagnostics;
using System.Runtime.InteropServices;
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
        // ShouldTerminate alone: a process that started before the scope (here the test host) is not terminated.
        // The owner-process path in Dispose is covered by Tracked_window_that_refuses_WM_CLOSE_... below.
        var created = DateTime.UtcNow;
        Assert.False(LaunchedAppScope.ShouldTerminate(Environment.ProcessId, created));
    }

    [Fact]
    public void Tracked_window_that_refuses_WM_CLOSE_in_a_pre_existing_process_leaves_the_process_alive()
    {
        // A helper process started before the scope owns a hidden window that ignores WM_CLOSE, so Dispose reaches
        // the owner-process path. Without the ShouldTerminate check there, Dispose kills the helper.
        using var helper = StubbornWindowHost.Start();
        Thread.Sleep(50);
        var scope = new LaunchedAppScope();
        scope.TrackHandle((int)helper.Handle);
        scope.Dispose();
        Assert.False(helper.Process.HasExited, "the pre-existing owner process must not be terminated");
        Assert.True(StubbornWindowHost.IsWindow(helper.Handle));
    }

    [Fact]
    public void Missing_process_is_not_terminated() =>
        Assert.False(LaunchedAppScope.ShouldTerminate(int.MaxValue - 1, DateTime.UtcNow));

    /// <summary>
    /// A windowless powershell.exe that creates a hidden WS_POPUP window ignoring WM_CLOSE and pumps messages.
    /// It prints the window handle, then runs until the test kills it. Never shown; no input.
    /// </summary>
    private sealed class StubbornWindowHost : IDisposable
    {
        private const string Script = """
            $ErrorActionPreference = 'Stop'
            Add-Type -TypeDefinition @'
            using System;
            using System.Runtime.InteropServices;
            public static class Stub {
                delegate IntPtr WndProc(IntPtr h, uint m, IntPtr w, IntPtr l);
                [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
                struct WNDCLASSEXW { public uint cbSize, style; public IntPtr lpfnWndProc; public int cbClsExtra, cbWndExtra;
                    public IntPtr hInstance, hIcon, hCursor, hbrBackground; public string lpszMenuName, lpszClassName; public IntPtr hIconSm; }
                [StructLayout(LayoutKind.Sequential)]
                struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }
                [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern ushort RegisterClassExW(ref WNDCLASSEXW c);
                [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateWindowExW(uint ex, string cls, string n, uint st, int x, int y, int w, int h, IntPtr p, IntPtr m, IntPtr i, IntPtr a);
                [DllImport("user32.dll")] static extern IntPtr DefWindowProcW(IntPtr h, uint m, IntPtr w, IntPtr l);
                [DllImport("user32.dll")] static extern int GetMessageW(out MSG m, IntPtr h, uint a, uint b);
                [DllImport("user32.dll")] static extern bool TranslateMessage(ref MSG m);
                [DllImport("user32.dll")] static extern IntPtr DispatchMessageW(ref MSG m);
                [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandleW(string n);
                static WndProc proc = Proc;
                static IntPtr Proc(IntPtr h, uint m, IntPtr w, IntPtr l) { return m == 0x0010 ? IntPtr.Zero : DefWindowProcW(h, m, w, l); }
                public static long Create() {
                    WNDCLASSEXW c = new WNDCLASSEXW();
                    c.cbSize = (uint)Marshal.SizeOf(typeof(WNDCLASSEXW));
                    c.lpfnWndProc = Marshal.GetFunctionPointerForDelegate(proc);
                    c.hInstance = GetModuleHandleW(null);
                    c.lpszClassName = "WinGuiMcpTestStubborn";
                    RegisterClassExW(ref c);
                    return (long)CreateWindowExW(0, c.lpszClassName, "", 0x80000000, 0, 0, 1, 1, IntPtr.Zero, IntPtr.Zero, c.hInstance, IntPtr.Zero);
                }
                public static void Loop() { MSG m; while (GetMessageW(out m, IntPtr.Zero, 0, 0) > 0) { TranslateMessage(ref m); DispatchMessageW(ref m); } }
            }
            '@
            [Console]::Out.WriteLine([Stub]::Create())
            [Console]::Out.Flush()
            [Stub]::Loop()
            """;

        public Process Process { get; }
        public IntPtr Handle { get; }

        private StubbornWindowHost(Process process, IntPtr handle)
        {
            Process = process;
            Handle = handle;
        }

        public static StubbornWindowHost Start()
        {
            var encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(Script));
            var p = Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -EncodedCommand " + encoded)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            })!;
            var line = p.StandardOutput.ReadLineAsync();
            if (!line.Wait(TimeSpan.FromSeconds(60)) || !long.TryParse(line.Result, out var h) || h == 0)
            {
                try { p.Kill(); } catch (InvalidOperationException) { }
                throw new InvalidOperationException("Helper window was not created: " + p.StandardError.ReadToEnd());
            }
            return new StubbornWindowHost(p, (IntPtr)h);
        }

        public void Dispose()
        {
            try { if (!Process.HasExited) Process.Kill(); } catch (InvalidOperationException) { }
            Process.Dispose();
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsWindow(IntPtr hWnd);
    }
}
