using WinGuiMcp.Common;
using WinGuiMcp.Platform;

namespace WinGuiMcp.Tests;

public class UiaDispatcherTests
{
    [Fact]
    public async Task WorkIsSerializedOnOneMtaThread()
    {
        using var dispatcher = new UiaDispatcher();
        var calls = Enumerable.Range(0, 20).Select(_ => dispatcher.InvokeAsync(() =>
            (Environment.CurrentManagedThreadId, Thread.CurrentThread.GetApartmentState())));
        var results = await Task.WhenAll(calls);
        Assert.Single(results.Select(result => result.Item1).Distinct());
        Assert.All(results, result => Assert.Equal(ApartmentState.MTA, result.Item2));
    }

    [Fact]
    public async Task CancellationPreventsQueuedWorkFromRunning()
    {
        using var dispatcher = new UiaDispatcher();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var first = dispatcher.InvokeAsync(() => { entered.Set(); release.Wait(); return 1; });
        Assert.True(entered.Wait(3000));
        using var cancellation = new CancellationTokenSource();
        var ran = false;
        var second = dispatcher.InvokeAsync(() => { ran = true; return 2; }, cancellation.Token);
        cancellation.Cancel();
        release.Set();
        await first;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
        Assert.False(ran);
    }

    [Fact]
    public async Task CancellationDoesNotPretendToRevokeRunningWork()
    {
        using var dispatcher = new UiaDispatcher();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var cancellation = new CancellationTokenSource();
        var task = dispatcher.InvokeAsync(() => { entered.Set(); release.Wait(); return 7; }, cancellation.Token);
        try
        {
            Assert.True(entered.Wait(3000));
            cancellation.Cancel();
            Assert.False(task.IsCompleted);
        }
        finally { release.Set(); }
        Assert.Equal(7, await task);
    }

    [Fact]
    public async Task TimedOutCall_ReportsAnUnknownOutcomeAndRunsOnce()
    {
        using var dispatcher = new UiaDispatcher(TimeSpan.FromMilliseconds(500));
        using var release = new ManualResetEventSlim();
        var runs = 0;
        try
        {
            var error = await TimeOut(dispatcher, () => { Interlocked.Increment(ref runs); release.Wait(); });
            Assert.True((bool)error.Error.Details!["outcomeUnknown"]!);
            Assert.Equal(2, await dispatcher.InvokeAsync(() => 2));
        }
        finally { release.Set(); }
        Assert.Equal(1, runs);
    }

    [Fact]
    public async Task ACallThatStopsMakingProgress_TimesOut()
    {
        using var dispatcher = new UiaDispatcher(TimeSpan.FromMilliseconds(500));
        using var release = new ManualResetEventSlim();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var error = await TimeOut(dispatcher, () =>
            {
                for (var i = 0; i < 8; i++) { Thread.Sleep(100); UiaCall.ReportProgress(); }
                release.Wait();
            });
            Assert.True((bool)error.Error.Details!["outcomeUnknown"]!);
            Assert.True(watch.ElapsedMilliseconds >= 1200, $"{watch.ElapsedMilliseconds} ms"); // 0.8 s of progress, then the full limit
            Assert.Equal(2, await dispatcher.InvokeAsync(() => 2));
        }
        finally { release.Set(); }
    }

    [Fact]
    public async Task CallsQueuedBehindATimeout_FailWithoutRunning()
    {
        using var dispatcher = new UiaDispatcher(TimeSpan.FromSeconds(1));
        using var release = new ManualResetEventSlim();
        try
        {
            var stuck = dispatcher.InvokeAsync(() => { release.Wait(); return 1; });
            await Task.Delay(300); // the queued call's own deadline must come later than the stuck one's
            var ran = false;
            var queued = dispatcher.InvokeAsync(() => ran = true);
            await Assert.ThrowsAsync<ToolException>(() => stuck);
            var error = await Assert.ThrowsAsync<ToolException>(() => queued);
            Assert.Equal(ErrorCodes.Timeout, error.Error.Code);
            Assert.False((bool)error.Error.Details!["outcomeUnknown"]!);
            Assert.Equal(2, await dispatcher.InvokeAsync(() => 2));
            Assert.False(ran);
        }
        finally { release.Set(); }
    }

    [Fact]
    public async Task StuckWorkersAreLimited_AndCallsWorkAgainWhenOneReturns()
    {
        using var dispatcher = new UiaDispatcher(TimeSpan.FromMilliseconds(500), maxStuckWorkers: 2);
        using var releaseFirst = new ManualResetEventSlim();
        using var releaseSecond = new ManualResetEventSlim();
        try
        {
            await TimeOut(dispatcher, releaseFirst.Wait);
            await TimeOut(dispatcher, releaseSecond.Wait);

            var ran = false;
            var error = await Assert.ThrowsAsync<ToolException>(() => dispatcher.InvokeAsync(() => ran = true));
            Assert.Equal(ErrorCodes.Timeout, error.Error.Code);
            Assert.Contains("restart the server", error.Error.Message);
            Assert.True((bool)error.Error.Details!["workerUnavailable"]!);
            Assert.False((bool)error.Error.Details!["outcomeUnknown"]!);
            Assert.False(ran);

            releaseFirst.Set();
            var result = 0;
            for (var i = 0; i < 100 && result == 0; i++)
            {
                try { result = await dispatcher.InvokeAsync(() => 2); }
                catch (ToolException) { await Task.Delay(50); }
            }
            Assert.Equal(2, result);
        }
        finally
        {
            releaseFirst.Set();
            releaseSecond.Set();
        }
    }

    [Fact]
    public async Task ACallThatReturnsRightAtItsTimeout_NeverLosesAWorker()
    {
        // With one stuck worker allowed, a worker that is counted twice or runs beside its replacement leaves none for good.
        using var dispatcher = new UiaDispatcher(TimeSpan.FromMilliseconds(5), maxStuckWorkers: 1);
        for (var i = 0; i < 150; i++)
        {
            await WaitUntilItAnswers(dispatcher);
            // Each call returns at the very moment it is marked as timed out.
            var calls = Enumerable.Range(0, 3).Select(_ => dispatcher.InvokeAsync(() =>
            {
                while (true)
                {
                    try { UiaCall.ThrowIfAbandoned(); }
                    catch (OperationCanceledException) { return 1; }
                }
            })).ToArray();
            foreach (var call in calls)
            {
                try { await call; }
                catch (ToolException) { }
            }
        }
        await WaitUntilItAnswers(dispatcher);
    }

    private static async Task WaitUntilItAnswers(UiaDispatcher dispatcher)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (true)
        {
            try { Assert.Equal(2, await dispatcher.InvokeAsync(() => 2)); return; }
            catch (ToolException) when (DateTime.UtcNow < deadline) { await Task.Delay(1); }
        }
    }

    private static async Task<ToolException> TimeOut(UiaDispatcher dispatcher, System.Action block)
    {
        var error = await Assert.ThrowsAsync<ToolException>(() => dispatcher.InvokeAsync(() => { block(); return 1; }));
        Assert.Equal(ErrorCodes.Timeout, error.Error.Code);
        return error;
    }
}
