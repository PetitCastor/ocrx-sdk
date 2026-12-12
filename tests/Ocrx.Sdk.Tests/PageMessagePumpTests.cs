using Xunit;

namespace Ocrx.Sdk.Tests;

/// <summary>
/// Page messages reach the plugin off the tick loop, one at a time, in order, and a page that floods
/// the plugin cannot grow its memory without bound.
/// </summary>
public class PageMessagePumpTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task Enqueue_DeliversEveryMessage_InOrder_NeverTwoAtOnce()
    {
        var delivered = new List<string>();
        var running = 0;
        var overlapped = false;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pump = new PageMessagePump(async (json, _) =>
        {
            if (Interlocked.Increment(ref running) > 1)
                overlapped = true;
            await Task.Yield();
            lock (delivered)
                delivered.Add(json);
            Interlocked.Decrement(ref running);
            if (json == "49")
                done.SetResult();
        }, _ => { });

        for (var i = 0; i < 50; i++)
            pump.Enqueue(i.ToString(), CancellationToken.None);
        await done.Task.WaitAsync(Patience);

        Assert.False(overlapped);
        Assert.Equal(Enumerable.Range(0, 50).Select(i => i.ToString()), delivered);
    }

    [Fact]
    public async Task Enqueue_ReturnsWhileThePluginIsStillHandlingAMessage()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pump = new PageMessagePump(async (_, _) =>
        {
            entered.TrySetResult();
            await release.Task;
        }, _ => { });

        pump.Enqueue("first", CancellationToken.None);
        await entered.Task.WaitAsync(Patience);
        pump.Enqueue("second", CancellationToken.None);   // returns although the first is still running

        release.SetResult();
    }

    [Fact]
    public async Task Enqueue_PastTheQueueLimit_DropsTheNewest_AndLogsOncePerStretch()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allDelivered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var expected = 1 + PluginPage.MaxQueuedMessages;
        var delivered = 0;
        var logs = new List<string>();
        var pump = new PageMessagePump(async (json, _) =>
        {
            entered.TrySetResult();
            await release.Task;
            if (Interlocked.Increment(ref delivered) == expected)
                allDelivered.SetResult();
        }, logs.Add);

        pump.Enqueue("held", CancellationToken.None);
        await entered.Task.WaitAsync(Patience);   // the reader holds "held"; the queue is empty
        for (var i = 0; i < PluginPage.MaxQueuedMessages; i++)
            pump.Enqueue($"queued {i}", CancellationToken.None);
        for (var i = 0; i < 3; i++)
            pump.Enqueue($"dropped {i}", CancellationToken.None);

        Assert.Single(logs);
        Assert.Contains("dropping", logs[0]);

        release.SetResult();
        await allDelivered.Task.WaitAsync(Patience);
        Assert.Equal(expected, Volatile.Read(ref delivered));
    }

    [Fact]
    public async Task AThrowingDelivery_IsLogged_AndTheLoopKeepsDelivering()
    {
        var logs = new List<string>();
        var next = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pump = new PageMessagePump((json, _) =>
        {
            if (json == "bad")
                throw new InvalidOperationException("log is gone");
            next.SetResult();
            return Task.CompletedTask;
        }, message => { lock (logs) logs.Add(message); });

        pump.Enqueue("bad", CancellationToken.None);
        pump.Enqueue("good", CancellationToken.None);
        await next.Task.WaitAsync(Patience);

        lock (logs)
            Assert.Contains(logs, line => line.Contains("log is gone"));
    }

    [Fact]
    public async Task AMessageWhoseRunHasEnded_IsSkipped()
    {
        var delivered = new List<string>();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pump = new PageMessagePump((json, _) =>
        {
            lock (delivered)
                delivered.Add(json);
            if (json == "live")
                done.SetResult();
            return Task.CompletedTask;
        }, _ => { });
        using var ended = new CancellationTokenSource();
        await ended.CancelAsync();

        pump.Enqueue("stale", ended.Token);
        pump.Enqueue("live", CancellationToken.None);
        await done.Task.WaitAsync(Patience);

        Assert.Equal(["live"], delivered);
    }
}
