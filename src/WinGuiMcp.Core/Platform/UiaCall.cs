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

    /// <summary>Runs <paramref name="action"/> with this call as the current one of the thread.</summary>
    public T Run<T>(Func<T> action)
    {
        var previous = _current;
        _current = this;
        try { return action(); }
        finally { _current = previous; }
    }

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
