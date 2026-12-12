using System.Threading.Channels;

namespace Ocrx.Sdk;

/// <summary>
/// Carries messages from the plugin's page to <see cref="IOcrxPlugin.OnPageMessage"/> off the tick
/// loop, one at a time and in the order they arrived.
/// </summary>
/// <remarks>
/// Not a <c>Task.Run</c> per message, as <see cref="TickDispatcher.OpenSettings"/> is: an open request
/// is idempotent, but page messages are the user's actions in order ("pick this date", then "apply"),
/// and two of them running at once could land in either order. A single reader keeps them serial.
/// Bounded, because the page is outside the plugin's control: a page that posts faster than the plugin
/// handles must not grow the plugin's memory without limit, so past
/// <see cref="PluginPage.MaxQueuedMessages"/> waiting messages the newest is dropped and logged once
/// per stretch of drops.
/// </remarks>
internal sealed class PageMessagePump
{
    private readonly Channel<(string Json, CancellationToken Ct)> _queue =
        Channel.CreateBounded<(string, CancellationToken)>(new BoundedChannelOptions(PluginPage.MaxQueuedMessages)
        {
            SingleReader = true,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.Wait,
        });

    private readonly Func<string, CancellationToken, Task> _deliver;
    private readonly Action<string> _log;
    private int _started;
    private bool _dropping;

    /// <param name="deliver">Hands one message to the plugin; must not throw (it logs instead).</param>
    /// <param name="log">Where a drop is reported.</param>
    public PageMessagePump(Func<string, CancellationToken, Task> deliver, Action<string> log)
    {
        _deliver = deliver;
        _log = log;
    }

    /// <summary>
    /// Queues one message and returns at once. Called from the tick loop only (the single writer).
    /// </summary>
    public void Enqueue(string json, CancellationToken ct)
    {
        if (Interlocked.Exchange(ref _started, 1) == 0)
            _ = Task.Run(DrainAsync, CancellationToken.None);

        if (_queue.Writer.TryWrite((json, ct)))
        {
            _dropping = false;
            return;
        }

        if (_dropping)
            return;

        _dropping = true;
        _log($"page messages arrive faster than the plugin handles them; dropping new ones until " +
             $"fewer than {PluginPage.MaxQueuedMessages} wait");
    }

    // Parked on the channel between messages, which holds no thread. Lives as long as the process,
    // like the dispatcher that owns it; a message whose session token has fired is skipped, since the
    // run it belonged to is over.
    private async Task DrainAsync()
    {
        while (await _queue.Reader.WaitToReadAsync())
        {
            while (_queue.Reader.TryRead(out var message))
            {
                if (message.Ct.IsCancellationRequested)
                    continue;

                try
                {
                    await _deliver(message.Json, message.Ct);
                }
                catch (Exception ex)
                {
                    // _deliver already logs the plugin's own failures; this guards the loop itself
                    // (a throwing log, say). Ending here would leave every later page message queued
                    // behind a reader that is gone, for the rest of the process.
                    _log($"page message delivery failed: {ex.Message}");
                }
            }
        }
    }
}
