using System.Text.Json;
using Ocrx.Sdk;

namespace Ocrx.Sdk.Testing.Tests;

/// <summary>
/// A plugin with a page that answers "ping" with a one-shot "pong" and keeps a "count" state
/// message current — the two kinds of answer a page gets.
/// </summary>
internal sealed class EchoPagePlugin : IOcrxPlugin
{
    private int _pings;

    public string Name => "echo";
    public IReadOnlyList<RoiSubscription> Rois => [];
    public bool HasPage => true;

    public Task OnTickAsync(TickContext ctx, CancellationToken ct) => Task.CompletedTask;

    public async Task OnPageMessage(string json, IPluginServices services, CancellationToken ct)
    {
        using var message = JsonDocument.Parse(json);
        if (message.RootElement.GetProperty("type").GetString() != "ping")
            return;

        _pings++;
        await services.SendToPageAsync("""{"type":"pong"}""", ct);
        await services.PostToPageAsync($$"""{"type":"count","pings":{{_pings}}}""", ct);
    }
}
