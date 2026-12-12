using Ocrx.Contracts;
using Ocrx.Contracts.Proto;

namespace Ocrx.Sdk.Tests;

/// <summary>
/// An <see cref="IPluginOutput"/> that keeps what was written. The host's user-visible behaviour —
/// the summary, the waiting line, the reconnect notice — is output, so the tests need to read it
/// back; going through the real console would mean a process-global
/// <see cref="Console.SetOut"/> that no two parallel tests could hold at once.
/// </summary>
internal sealed class RecordingOutput : IPluginOutput
{
    private readonly Lock _gate = new();
    private readonly List<string> _lines = [];

    public IReadOnlyList<string> Lines
    {
        get { lock (_gate) return _lines.ToArray(); }
    }

    /// <summary>Everything written, joined — for asserting on a fragment without caring which line
    /// it landed on.</summary>
    public string Text => string.Join(Environment.NewLine, Lines);

    public void WriteLine(string message = "")
    {
        lock (_gate) _lines.Add(message);
    }

    /// <summary>Dropped: a status row is transient by construction and asserting on one would be
    /// asserting on a redraw.</summary>
    public void UpdateStatus(string statusText) { }
}

/// <summary>
/// A plugin that does nothing but remember what the host did to it.
/// </summary>
internal sealed class StubPlugin : IOcrxPlugin
{
    private readonly Func<TickContext, CancellationToken, Task>? _onTick;
    private readonly Func<ApplySettings, IPluginServices, CancellationToken, Task>? _onApply;
    private readonly Func<IPluginServices, CancellationToken, Task>? _onConnected;
    private readonly Func<IPluginServices, CancellationToken, Task>? _onOpenSettings;
    private readonly Func<string, IPluginServices, CancellationToken, Task>? _onPageMessage;

    public StubPlugin(Func<TickContext, CancellationToken, Task>? onTick = null,
        RoiErrorPolicy errorPolicy = RoiErrorPolicy.PassThrough,
        Func<ApplySettings, IPluginServices, CancellationToken, Task>? onApply = null,
        Func<IPluginServices, CancellationToken, Task>? onConnected = null,
        Func<IPluginServices, CancellationToken, Task>? onOpenSettings = null,
        Func<string, IPluginServices, CancellationToken, Task>? onPageMessage = null)
    {
        _onTick = onTick;
        ErrorPolicy = errorPolicy;
        _onApply = onApply;
        _onConnected = onConnected;
        _onOpenSettings = onOpenSettings;
        _onPageMessage = onPageMessage;
    }

    public string Name { get; init; } = "stub";

    public IReadOnlyList<RoiSubscription> Rois { get; init; } =
        [new RoiSubscription("panel", new RoiRect(10, 10, 40, 20), 1.0, RoiKind.Text)];

    public RoiErrorPolicy ErrorPolicy { get; }

    public List<SessionEvent> Events { get; } = [];
    public List<TickData> Ticks { get; } = [];
    public List<TickData> ManualTicks { get; } = [];
    public List<ApplySettings> Applied { get; } = [];

    /// <summary>Extra lines the host must print under its own summary.</summary>
    public List<string> Summary { get; } = [];

    public async Task OnTickAsync(TickContext ctx, CancellationToken ct)
    {
        Ticks.Add(ctx.Tick);
        if (_onTick is not null)
            await _onTick(ctx, ct);
    }

    public Task OnManualTickAsync(TickContext ctx, CancellationToken ct)
    {
        ManualTicks.Add(ctx.Tick);
        return OnTickAsync(ctx, ct);
    }

    public async Task OnApplySettings(ApplySettings apply, IPluginServices services,
        CancellationToken ct)
    {
        Applied.Add(apply);
        if (_onApply is not null)
            await _onApply(apply, services, ct);
    }

    public bool HasSettingsWindow { get; init; }

    public Task OnOpenSettings(IPluginServices services, CancellationToken ct)
        => _onOpenSettings?.Invoke(services, ct) ?? Task.CompletedTask;

    public bool HasPage { get; init; }

    public Task OnPageMessage(string json, IPluginServices services, CancellationToken ct)
        => _onPageMessage?.Invoke(json, services, ct) ?? Task.CompletedTask;

    public Task OnConnectedAsync(IPluginServices services, CancellationToken ct)
        => _onConnected?.Invoke(services, ct) ?? Task.CompletedTask;

    public void OnSessionEvent(SessionEvent evt) => Events.Add(evt);

    public IEnumerable<string> SummaryLines() => Summary;
}

/// <summary>
/// Builds ticks the way the engine would have sent them — a <see cref="TickResult"/> through
/// <see cref="TickData.From"/> — rather than faking the SDK type, so a tick that could never arrive
/// on the wire cannot pass a test.
/// </summary>
internal static class TickFactory
{
    public static TickData Tick(ulong seq = 1, bool manual = false,
        params (string RoiId, string Text, bool Error)[] rois)
    {
        var proto = new TickResult
        {
            TimestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            FrameSeq = seq,
            FrameWidth = 2560,
            FrameHeight = 1440,
            Manual = manual,
        };

        foreach (var (roiId, text, error) in rois)
        {
            proto.Results.Add(error
                ? new RoiResult { RoiId = roiId, Error = true, ErrorMessage = "ROI outside the frame." }
                : new RoiResult
                {
                    RoiId = roiId,
                    Kind = RoiResultKind.Text,
                    FrameRect = new RoiRect(10, 10, 40, 20).ToProto(),
                    EffectiveScale = 1.0,
                    Text = text,
                });
        }

        return TickData.From(proto);
    }
}

/// <summary>A sink that remembers what it received, for asserting order and delivery without a real
/// I/O destination. <see cref="ThrowOnEmit"/> stands in for a sink that fails on a transient error.</summary>
internal sealed class FakeRecordSink : IRecordSink
{
    private readonly Lock _gate = new();
    private readonly List<CaptureRecord> _received = [];

    public bool ThrowOnEmit { get; init; }

    public bool Disposed { get; private set; }

    public IReadOnlyList<CaptureRecord> Received
    {
        get { lock (_gate) return _received.ToArray(); }
    }

    public ValueTask EmitAsync(CaptureRecord record, CancellationToken ct)
    {
        if (ThrowOnEmit)
            throw new InvalidOperationException("simulated sink failure");

        lock (_gate) _received.Add(record);
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return ValueTask.CompletedTask;
    }
}
