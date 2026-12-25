using System.Runtime.InteropServices;

namespace WinGuiMcp.Platform;

/// <summary>
/// One call running on a <see cref="UiaDispatcher"/> worker. A blocked native call cannot be stopped, so when it times out
/// the call is marked abandoned instead. If it later returns, its thread must not act any more: everything that changes
/// an application, writes a file or changes the session checks <see cref="ThrowIfAbandoned"/> right before doing so.
/// </summary>
internal sealed class UiaCall
{
    [ThreadStatic] private static UiaCall? _current;
    private volatile bool _abandoned;
    private volatile nint _target;
    private long _progress; // Stopwatch timestamp; 0 before the first report

    public bool IsAbandoned => _abandoned;

    public void Abandon() => _abandoned = true;

    /// <summary>The window the call works on, as last named by <see cref="SetTarget"/>; 0 when none was. For error details.</summary>
    public nint Target => _target;

    /// <summary>Names the window the current call works on. No effect outside a dispatcher call.</summary>
    public static void SetTarget(nint window)
    {
        if (_current is { } call && window != 0)
            call._target = window;
    }

    /// <summary>
    /// Says that the current call has just done a step of its own work, so it is not stuck: its deadline starts again. For work
    /// that is slow on purpose, and once an action has been carried out. Never while waiting for an application. No effect outside a dispatcher call.
    /// </summary>
    public static void ReportProgress()
    {
        if (_current is { } call)
            Volatile.Write(ref call._progress, System.Diagnostics.Stopwatch.GetTimestamp());
    }

    /// <summary>The time since the last <see cref="ReportProgress"/>; the maximum when there was none.</summary>
    public TimeSpan SinceProgress =>
        Volatile.Read(ref _progress) is var at and not 0 ? System.Diagnostics.Stopwatch.GetElapsedTime(at) : TimeSpan.MaxValue;

    /// <summary>Runs <paramref name="action"/> with this call as the current one of the thread.</summary>
    public T Run<T>(Func<T> action)
    {
        var previous = _current;
        _current = this;
        try { return action(); }
        finally { _current = previous; }
    }

    /// <summary>
    /// Whether UI Automation gave up waiting for the application. FlaUI says so with <see cref="TimeoutException"/> only for
    /// pattern calls and attaching: reading a property and setting the focus give the <see cref="COMException"/> itself, and
    /// getting a pattern hides it in a "not supported" error.
    /// </summary>
    public static bool IsTimeout(Exception? error) =>
        error is not null && (error is TimeoutException or COMException { HResult: UiaTimeout } || IsTimeout(error.InnerException));

    private const int UiaTimeout = unchecked((int)0x80131505); // UIA_E_TIMEOUT

    /// <summary>Whether a fallback may follow: not when the application hangs, and not when this call was reported as timed out.</summary>
    public static bool MayGoOnAfter(Exception error) => !IsTimeout(error) && error is not OperationCanceledException;

    /// <summary>
    /// Stops a call that was reported as timed out. No effect on other threads. Nobody receives the exception, and a
    /// <c>catch</c> on the way may swallow it, so each place that acts checks for itself.
    /// </summary>
    public static void ThrowIfAbandoned()
    {
        if (_current is { IsAbandoned: true })
            throw new OperationCanceledException("This call was reported as timed out; it must not act any more.");
    }
}
