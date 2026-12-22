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

    public bool IsAbandoned => _abandoned;

    public void Abandon() => _abandoned = true;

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
