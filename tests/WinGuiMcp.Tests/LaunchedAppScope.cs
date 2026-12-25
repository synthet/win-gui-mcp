using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using WinGuiMcp.Common;

namespace WinGuiMcp.Tests;

/// <summary>
/// Closes windows and processes opened by integration gate tests. It closes tracked windows, but terminates
/// only processes started after the scope was created: Notepad, Explorer and Calculator can put a new window in a
/// process that already existed (the user's own Notepad, the Explorer shell), and killing it would lose the user's work.
/// </summary>
internal sealed class LaunchedAppScope : IDisposable
{
    private const uint WmClose = 0x0010;

    private readonly HashSet<int> _handles = [];
    private readonly HashSet<int> _pids = [];
    private readonly DateTime _createdUtc = DateTime.UtcNow;
    private bool _disposed;

    public void Track(object launchResult)
    {
        var json = ToolResponse.Serialize(launchResult);
        using var doc = JsonDocument.Parse(json);
        // isNew: false means launch_app returned a window that existed before the test: never close it.
        if (doc.RootElement.TryGetProperty("isNew", out var isNew) && isNew.ValueKind == JsonValueKind.False)
            return;
        TrackHandle(doc.RootElement.GetProperty("handle").GetInt32());

        if (doc.RootElement.TryGetProperty("pid", out var pidElement))
            TrackPid(pidElement.GetInt32());
    }

    public void TrackHandle(int handle)
    {
        if (handle != 0)
            _handles.Add(handle);
    }

    /// <summary>Leaves a window open that turned out to hold something of the user.</summary>
    public void Release(int handle) => _handles.Remove(handle);

    public void TrackPid(int pid)
    {
        if (pid > 0)
            _pids.Add(pid);
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;

        foreach (var handle in _handles)
            TryCloseWindow(handle);

        Thread.Sleep(250);

        foreach (var handle in _handles)
        {
            if (IsWindow(handle))
                TryCloseWindow(handle);
        }

        Thread.Sleep(250);

        foreach (var pid in _pids)
        {
            if (ShouldTerminate(pid, _createdUtc))
                TryTerminateProcess(pid);
        }

        foreach (var handle in _handles)
        {
            if (!IsWindow(handle))
                continue;

            GetWindowThreadProcessId(handle, out var pid);
            if (pid > 0 && ShouldTerminate((int)pid, _createdUtc))
                TryTerminateProcess((int)pid);
        }
    }

    /// <summary>
    /// True only for a process that started after <paramref name="scopeCreatedUtc"/>. A process that already existed,
    /// has exited, or whose start time can't be read is left alone.
    /// </summary>
    internal static bool ShouldTerminate(int pid, DateTime scopeCreatedUtc)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.StartTime.ToUniversalTime() >= scopeCreatedUtc;
        }
        catch
        {
            return false;
        }
    }

    private static void TryCloseWindow(int handle)
    {
        try
        {
            if (!IsWindow(handle))
                return;

            _ = SendMessage(handle, WmClose, IntPtr.Zero, IntPtr.Zero);
        }
        catch
        {
            // Best-effort cleanup for test hygiene.
        }
    }

    private static void TryTerminateProcess(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            if (process.HasExited)
                return;

            if (!process.CloseMainWindow())
                Thread.Sleep(300);

            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (ArgumentException)
        {
            // Process already exited.
        }
        catch (InvalidOperationException)
        {
            // Process exited between checks.
        }
        catch
        {
            // Best-effort cleanup for test hygiene.
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
}
