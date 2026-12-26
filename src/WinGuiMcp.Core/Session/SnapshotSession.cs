using WinGuiMcp.Platform;

namespace WinGuiMcp.Session;

/// <summary>
/// Thread-safe: tools that skip the UIA worker touch it while the worker runs, and a call that timed out can return beside
/// the new worker. Such a call can no longer change anything here (<see cref="UiaCall.ThrowIfAbandoned"/>, checked under the lock).
/// </summary>
public sealed class SnapshotSession
{
    public static readonly TimeSpan DefaultIdleTimeout = TimeSpan.FromMinutes(30);

    private readonly IClock _clock;
    private readonly TimeSpan _idleTimeout;

    public SnapshotSession(IClock clock, TimeSpan? idleTimeout = null)
    {
        _clock = clock;
        _idleTimeout = idleTimeout ?? DefaultIdleTimeout;
    }

    public RefTable RefTable { get; } = new();

    /// <summary>What the last screenshots showed.</summary>
    internal ScreenViews Views { get; init; } = new();

    public DateTimeOffset LastActivity { get; private set; }

    private readonly object _gate = new();
    private readonly Dictionary<int, Guid> _snapshotsByWindow = new();
    private readonly Dictionary<int, nint> _windowRegistry = new();
    private readonly Dictionary<nint, int> _handleToIndex = new();
    private int _nextWindowIndex = 1;

    public string AllocateElementRef(int windowIndex)
    {
        lock (_gate)
        {
            return Common.RefFormat.Format(windowIndex, RefTable.Issue(windowIndex));
        }
    }

    public void TouchActivity()
    {
        lock (_gate)
        {
            UiaCall.ThrowIfAbandoned();
            LastActivity = _clock.UtcNow;
        }
    }

    /// <summary>Whether a window still exists. Replaced in tests.</summary>
    internal Func<nint, bool> IsOpen { get; init; } = NativeMethods.IsWindow;

    /// <summary>Runs before every tool: forgets everything after a long pause, and the refs of windows that have closed.</summary>
    public void EnsureNotExpired()
    {
        lock (_gate)
        {
            if (LastActivity != default && _clock.UtcNow - LastActivity > _idleTimeout)
                Clear();
            foreach (var closed in _handleToIndex.Keys.Where(handle => !IsOpen(handle)).ToList())
                RemoveWindow(closed);
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            UiaCall.ThrowIfAbandoned();
            _snapshotsByWindow.Clear();
            _windowRegistry.Clear();
            _handleToIndex.Clear();
            RefTable.Clear();
            Views.Clear();
            LastActivity = _clock.UtcNow;
        }
    }

    /// <summary>After a provider timeout: every ref issued so far is stale. Windows keep their index.</summary>
    public void InvalidateRefs()
    {
        lock (_gate)
        {
            _snapshotsByWindow.Clear();
            RefTable.Invalidate();
        }
    }

    public int RegisterWindow(nint handle)
    {
        lock (_gate)
        {
            TouchActivity();
            if (_handleToIndex.TryGetValue(handle, out var existing))
                return existing;

            var index = _nextWindowIndex++;
            _handleToIndex[handle] = index;
            _windowRegistry[index] = handle;
            return index;
        }
    }

    /// <summary>Null for a window that has closed, or that was never registered.</summary>
    public nint? TryGetHandle(int windowIndex)
    {
        lock (_gate)
            return _windowRegistry.TryGetValue(windowIndex, out var handle) ? handle : null;
    }

    public int? TryGetWindowIndex(nint handle)
    {
        lock (_gate)
            return _handleToIndex.TryGetValue(handle, out var index) ? index : null;
    }

    public Guid SetSnapshotId(int windowIndex, Guid snapshotId)
    {
        lock (_gate)
        {
            TouchActivity();
            RefTable.ClearForWindow(windowIndex);
            _snapshotsByWindow[windowIndex] = snapshotId;
            return snapshotId;
        }
    }

    public Guid? GetCurrentSnapshotId(int windowIndex)
    {
        lock (_gate)
            return _snapshotsByWindow.TryGetValue(windowIndex, out var id) ? id : null;
    }

    public void RemoveWindow(nint handle)
    {
        lock (_gate)
        {
            UiaCall.ThrowIfAbandoned();
            if (!_handleToIndex.TryGetValue(handle, out var index))
                return;

            RefTable.ClearForWindow(index);
            _snapshotsByWindow.Remove(index);
            _windowRegistry.Remove(index);
            _handleToIndex.Remove(handle);
        }
    }
}
