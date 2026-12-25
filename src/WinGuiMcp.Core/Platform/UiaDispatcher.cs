using System.Collections.Concurrent;
using WinGuiMcp.Common;

namespace WinGuiMcp.Platform;

/// <summary>
/// Serializes UIA calls on one worker thread. A provider call that times out keeps its thread, because a blocked COM call
/// cannot be stopped; that worker is abandoned and later calls get a new one, up to a limit of stuck workers.
/// </summary>
public sealed class UiaDispatcher : IDisposable
{
    /// <summary>At this many stuck workers no new one is started until one of them returns.</summary>
    public const int DefaultMaxStuckWorkers = 3;

    private static readonly Lazy<UiaDispatcher> Default = new(() => new UiaDispatcher());
    public static UiaDispatcher Shared => Default.Value;
    private readonly object _sync = new();
    private readonly TimeSpan _timeout;
    private readonly int _maxStuckWorkers;
    private readonly List<Worker> _stuckWorkers = [];
    private Worker? _worker; // null at the limit
    private bool _disposed;

    /// <summary>
    /// Raised after a worker is abandoned and before the timed-out call reports, so what it used can be dropped.
    /// Handlers must be quick and must not call the dispatcher.
    /// </summary>
    public event System.Action? WorkerAbandoned;

    public UiaDispatcher(TimeSpan? timeout = null) : this(timeout, DefaultMaxStuckWorkers) { }

    internal UiaDispatcher(TimeSpan? timeout, int maxStuckWorkers)
    {
        _timeout = timeout ?? TimeSpan.FromSeconds(15);
        if (_timeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(timeout));
        ArgumentOutOfRangeException.ThrowIfLessThan(maxStuckWorkers, 1);
        _maxStuckWorkers = maxStuckWorkers;
        _worker = new Worker(this);
    }

    public Task<T> InvokeAsync<T>(Func<T> action, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested) return Task.FromCanceled<T>(cancellationToken);
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new object();
        var call = new UiaCall();
        var started = false;
        Worker? worker;
        nint[] stuckTargets = [];
        lock (_sync)
        {
            if (_disposed) return Task.FromException<T>(new ObjectDisposedException(nameof(UiaDispatcher)));
            worker = _worker;
            if (worker is null)
                stuckTargets = _stuckWorkers.Select(w => w.StuckTarget).ToArray();
            else if (!worker.TryAdd(new WorkItem(Run, FailNotStarted)))
                return Task.FromException<T>(new ToolException(ErrorCodes.Timeout, "UIA queue is full; no action was started."));
        }
        return worker is null ? Task.FromException<T>(LimitReached(stuckTargets)) : ObserveAsync(worker);

        void Run()
        {
            lock (gate)
            {
                if (completion.Task.IsCompleted) return;
                if (cancellationToken.IsCancellationRequested) { completion.TrySetCanceled(cancellationToken); return; }
                started = true;
            }
            try
            {
                var result = call.Run(action);
                lock (gate) { if (!call.IsAbandoned) completion.TrySetResult(result); }
            }
            catch (OperationCanceledException) { lock (gate) { if (!call.IsAbandoned) completion.TrySetCanceled(cancellationToken); } }
            catch (Exception error)
            {
                // UI Automation has limits of its own; some are shorter than this dispatcher's.
                if (UiaCall.IsTimeout(error))
                    error = TimedOut($"UI Automation gave up waiting for the application ({error.Message}); the outcome is unknown and the call was not repeated. Inspect the application state before repeating it.");
                lock (gate) { if (!call.IsAbandoned) completion.TrySetException(error); }
            }
        }

        ToolException TimedOut(string message) =>
            new(ErrorCodes.Timeout, message, RelatedWindows.Explain(call.Target, new Dictionary<string, object?> { ["outcomeUnknown"] = true }));

        void FailNotStarted() => completion.TrySetException(new ToolException(ErrorCodes.Timeout,
            "Not started: an earlier UIA call timed out. Inspect the application state, then send this call again if it is still wanted.",
            new Dictionary<string, object?> { ["outcomeUnknown"] = false }));

        async Task<T> ObserveAsync(Worker worker)
        {
            using var registration = cancellationToken.Register(() =>
            {
                lock (gate) { if (!started) completion.TrySetCanceled(cancellationToken); }
            });
            using var timer = new Timer(self =>
            {
                lock (_sync) // always before gate
                {
                    lock (gate)
                    {
                        if (completion.Task.IsCompleted) return;
                        if (!started)
                        {
                            completion.TrySetException(new ToolException(ErrorCodes.Timeout, "UIA action timed out in the queue; it was not started.",
                                new Dictionary<string, object?> { ["outcomeUnknown"] = false }));
                            return;
                        }
                        // Still typing, for example: the full time counts from its last step.
                        if (_timeout - call.SinceProgress is var left && left > TimeSpan.Zero)
                        {
                            ((Timer)self!).Change(left, Timeout.InfiniteTimeSpan);
                            return;
                        }
                        // Both at once: a call that returns right now must not let its worker take another one.
                        worker.StuckTarget = call.Target;
                        worker.IsAbandoned = true;
                        call.Abandon(); // from here on Run leaves the completion to this timer
                    }
                    Replace(worker);
                }
                completion.TrySetException(TimedOut(
                    "UIA provider timed out; the native outcome is unknown and the call was not repeated. Inspect the application state before repeating it. Earlier refs are stale: take a new snapshot."));
            });
            timer.Change(_timeout, Timeout.InfiniteTimeSpan);
            return await completion.Task.ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Leaves an abandoned worker behind; call with <see cref="_sync"/> held. Its queued calls fail unstarted: they were
    /// sent before the timeout was known.
    /// </summary>
    private void Replace(Worker worker)
    {
        _stuckWorkers.Add(worker);
        foreach (var item in worker.CloseAndDrain()) item.FailNotStarted();
        _worker = null;
        // Handlers run under the lock, before the new worker starts, so none of its calls can see a ref from before the timeout.
        WorkerAbandoned?.Invoke();
        StartWorkerIfAllowed();
    }

    /// <summary>Call with <see cref="_sync"/> held.</summary>
    private void StartWorkerIfAllowed()
    {
        if (!_disposed && _worker is null && _stuckWorkers.Count < _maxStuckWorkers)
            _worker = new Worker(this);
    }

    private void OnWorkerExit(Worker worker)
    {
        lock (_sync)
        {
            if (!worker.IsAbandoned) return;
            _stuckWorkers.Remove(worker);
            StartWorkerIfAllowed();
        }
    }

    private static ToolException LimitReached(nint[] targets) => new(ErrorCodes.Timeout,
        $"Not started: {targets.Length} UIA calls are still stuck, which is the limit. Close or end the application that does not respond, or restart the server.",
        new Dictionary<string, object?>
        {
            ["workerUnavailable"] = true,
            ["outcomeUnknown"] = false,
            ["stuckWindows"] = targets.Where(t => t != 0).Distinct().Select(RelatedWindows.DescribeStuck).ToArray()
        });

    public void Dispose()
    {
        Worker? worker;
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            worker = _worker;
            worker?.Close();
        }
        worker?.Join(TimeSpan.FromSeconds(2));
    }

    private readonly record struct WorkItem(System.Action Run, System.Action FailNotStarted);

    private sealed class Worker
    {
        private readonly BlockingCollection<WorkItem> _queue = new(256);
        private readonly Thread _thread;

        /// <summary>Written under the dispatcher's lock and the lock of the call that timed out.</summary>
        public volatile bool IsAbandoned;

        /// <summary>The window of the call this worker is stuck in; 0 when not known. Guarded by the dispatcher's lock.</summary>
        public nint StuckTarget;

        public Worker(UiaDispatcher owner)
        {
            _thread = new Thread(() =>
            {
                try
                {
                    foreach (var item in _queue.GetConsumingEnumerable())
                    {
                        if (IsAbandoned) item.FailNotStarted();
                        else item.Run();
                    }
                }
                finally { owner.OnWorkerExit(this); }
            }) { IsBackground = true, Name = "WinGuiMcp.UIA" };
            _thread.SetApartmentState(ApartmentState.MTA);
            _thread.Start();
        }

        public bool TryAdd(WorkItem item) => _queue.TryAdd(item);

        public void Close() => _queue.CompleteAdding();

        public IReadOnlyList<WorkItem> CloseAndDrain()
        {
            if (!_queue.IsAddingCompleted) _queue.CompleteAdding();
            var items = new List<WorkItem>();
            while (_queue.TryTake(out var item)) items.Add(item);
            return items;
        }

        public void Join(TimeSpan timeout)
        {
            if (Thread.CurrentThread != _thread) _thread.Join(timeout);
        }
    }
}
