using Grpc.Core;
using Ocrx.Contracts;

namespace Ocrx.Sdk;

/// <summary>
/// The host's own <see cref="IPluginServices"/>: emit into the run's record list, dump through the
/// live client, log to the run's output.
/// </summary>
/// <remarks>
/// One instance for the whole run, not one per connect, so a plugin may hold on to the reference it
/// is handed. <see cref="Engine"/> is therefore mutable from the host's side — the value changes on
/// every reconnect, which is the point: a plugin that cached
/// <c>ctx.Services.Engine</c> across a reconnect would be reading the version of an engine that has
/// since been replaced by a different build.
/// </remarks>
internal sealed class PluginServices : IPluginServices
{
    private readonly List<CaptureRecord> _records;
    private readonly IPluginOutput _output;
    private readonly bool _verbose;

    /// <summary>
    /// Null when debug dumps are switched off in config, which is the ordinary case. Held as a
    /// delegate rather than as the client so the whole debug path can be absent rather than
    /// conditional at every call site.
    /// </summary>
    private readonly Func<RoiRect?, string, CancellationToken, Task<string?>>? _dumpFrame;

    /// <summary>
    /// Null only in tests that never exercise the calibration read. Not gated on the debug-frames
    /// setting the way <see cref="_dumpFrame"/> is: this one writes nothing, so there is nothing to
    /// switch off.
    /// </summary>
    private readonly Func<RoiSubscription, CancellationToken, Task<OcrRegionResult?>>? _readRoi;

    /// <summary>
    /// Null in the ordinary console run, where the printed summary is the only thing that reads
    /// <see cref="_records"/>. Set by <see cref="PluginHostOptions.RecordSink"/> for an embedding
    /// host — the replay harness, primarily — that needs the records themselves rather than a tally.
    /// </summary>
    private readonly Action<CaptureRecord>? _recordSink;

    private readonly PluginOutputPipeline _outputPipeline;

    public PluginServices(List<CaptureRecord> records, IPluginOutput output, bool verbose,
        Func<RoiRect?, string, CancellationToken, Task<string?>>? dumpFrame,
        Func<RoiSubscription, CancellationToken, Task<OcrRegionResult?>>? readRoi = null,
        Action<CaptureRecord>? recordSink = null, IRecordSink? sink = null,
        PluginOutputPipeline? outputPipeline = null)
    {
        _records = records;
        _output = output;
        _verbose = verbose;
        _dumpFrame = dumpFrame;
        _readRoi = readRoi;
        _recordSink = recordSink;
        _outputPipeline = outputPipeline
            ?? new PluginOutputPipeline(sink ?? NullRecordSink.Instance, output);
    }

    /// <summary>
    /// What the host last connected to. Set before <see cref="SessionEvent.Connected"/> is raised,
    /// so a plugin reading it from inside that handler sees the new engine, not the old one.
    /// </summary>
    public EngineInfo Engine { get; internal set; } = new("", 0, 0, 0, ReplayMode: false,
        OcrLanguage: "", ConnectedClients: [], ScanInterval: EngineDefaults.DefaultScanInterval);

    /// <summary>
    /// The current session's settings writer, installed by the host after each successful Track
    /// handshake. A delegate keeps this class testable without manufacturing a gRPC stream; it is
    /// always the live <see cref="TrackSession.PublishSettingsAsync(SettingsSpec, CancellationToken)"/> method in production.
    /// </summary>
    internal Func<SettingsSpec, CancellationToken, Task>? PublishSettingsHandler { get; set; }

    /// <summary>
    /// The current session's ROI writer, installed alongside <see cref="PublishSettingsHandler"/>
    /// and for the same reason; always the live
    /// <see cref="TrackSession.UpdateRoisAsync(IReadOnlyList{RoiSubscription}, CancellationToken)"/>
    /// in production.
    /// </summary>
    internal Func<IReadOnlyList<RoiSubscription>, CancellationToken, Task>? UpdateRoisHandler { get; set; }

    /// <summary>
    /// Recomposes and swaps the run's output sinks from a config. Supplied by the host, which owns
    /// the pipeline and the options a rebuild must honour; null in a test double that never
    /// exercises a live rebuild.
    /// </summary>
    internal Func<PluginConfig, CancellationToken, Task>? RebuildOutputsHandler { get; set; }

    /// <summary>
    /// The current session's page writer, installed by the host after each handshake of a plugin
    /// that declared <see cref="IOcrxPlugin.HasPage"/>, and never for one that did not — so a plugin
    /// with no page keeps what it posts and sends nothing. Always the live
    /// <see cref="TrackSession.PostToPageAsync"/> in production.
    /// </summary>
    internal Func<string, CancellationToken, Task>? PostToPageHandler { get; set; }

    /// <summary>The page's current state, per message type, for pages that open later.</summary>
    internal PageMessageStore PageState { get; } = new();

    // Orders page writes against a replay. Without it, a replay that snapshotted the store just before
    // a newer message of the same type could put the stale copy on the wire after the new one, and the
    // page would end up showing the older state.
    private readonly SemaphoreSlim _pageGate = new(1, 1);

    public Task PostToPageAsync(string json, CancellationToken ct = default)
        => PostRetainedAsync(json, type: null, ct);

    // async so that a null type faults the task, as every other argument failure here does.
    public async Task PostToPageAsync(string type, string json, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(type);
        await PostRetainedAsync(json, type, ct);
    }

    private async Task PostRetainedAsync(string json, string? type, CancellationToken ct)
    {
        await _pageGate.WaitAsync(ct);
        try
        {
            PageState.Retain(json, type);
            await WriteToPageAsync(json, ct);
        }
        finally
        {
            _pageGate.Release();
        }
    }

    public async Task SendToPageAsync(string json, CancellationToken ct = default)
    {
        PageMessageStore.Validate(json);

        await _pageGate.WaitAsync(ct);
        try
        {
            await WriteToPageAsync(json, ct);
        }
        finally
        {
            _pageGate.Release();
        }
    }

    /// <summary>
    /// Sends every retained message again, oldest first — a page has just opened and saw none of
    /// them. Called by the host on <c>PageOpened</c>.
    /// </summary>
    internal async Task ReplayPageAsync(CancellationToken ct)
    {
        await _pageGate.WaitAsync(ct);
        try
        {
            foreach (var json in PageState.Snapshot())
                await WriteToPageAsync(json, ct);
        }
        finally
        {
            _pageGate.Release();
        }
    }

    private async Task WriteToPageAsync(string json, CancellationToken ct)
    {
        if (PostToPageHandler is not { } post)
            return;

        try
        {
            await post(json, ct);
        }
        catch (Exception ex) when (IsSessionGone(ex, ct))
        {
            // The session ended under the write. The message is retained if it was posted, and the
            // engine sends PageOpened after the next handshake if the page is still showing.
            LogVerbose($"page message skipped — no live session: {ex.Message}");
        }
    }

    public async Task PublishSettingsAsync(SettingsSpec spec, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(spec);

        if (PublishSettingsHandler is not { } publish)
            return;

        try
        {
            await publish(spec, ct);
        }
        catch (Exception ex) when (IsSessionGone(ex, ct))
        {
            // The session ended between the check and the write. Not a failure the plugin can act
            // on: the engine gets a fresh spec when the plugin re-publishes on the next connect.
            LogVerbose($"settings publish skipped — no live session: {ex.Message}");
        }
    }

    public async Task UpdateRoisAsync(IReadOnlyList<RoiSubscription> rois, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(rois);

        if (UpdateRoisHandler is not { } update)
            return;

        try
        {
            await update(rois, ct);
        }
        catch (Exception ex) when (IsSessionGone(ex, ct))
        {
            // Same race as a settings publish: the session ended under the write. The runner reads
            // IOcrxPlugin.Rois again once the next session's writer is installed, so nothing is lost.
            LogVerbose($"ROI update skipped — no live session: {ex.Message}");
        }
    }

    /// <summary>
    /// Whether a request-stream write failed only because its session is over. Spelled with
    /// <c>||</c> on purpose: in <c>ex is A or B or C &amp;&amp; x</c> the <c>&amp;&amp;</c> binds to the whole
    /// <c>is</c> test, so a caller that had already cancelled would see a dead session's
    /// <see cref="ObjectDisposedException"/> leak. <see cref="InvalidOperationException"/> is
    /// gRPC's "the call is complete" when the engine dropped the call without a StreamEnd.
    /// </summary>
    private static bool IsSessionGone(Exception ex, CancellationToken ct)
        => ex is ObjectDisposedException or RpcException or InvalidOperationException
           || ex is OperationCanceledException && !ct.IsCancellationRequested;

    public Task RebuildOutputsAsync(PluginConfig config, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        return RebuildOutputsHandler?.Invoke(config, ct) ?? Task.CompletedTask;
    }

    public void Emit(CaptureRecord record)
    {
        _records.Add(record);
        _recordSink?.Invoke(record);          // legacy tee, unchanged
        _outputPipeline.Enqueue(record);       // fan to sinks off the tick thread

        // One output call per capture: each WriteLine erases/redraws the status bar, so five
        // separate calls would flicker it five times per tracker event.
        _output.WriteLine(string.Join(Environment.NewLine,
            "",
            $"===== {record.Plugin} capture ({record.Trigger}) at {record.Timestamp:HH:mm:ss.fff} =====",
            record.RawText,
            "=====================================================",
            ""));
    }

    public void EmitCleared(DateTime timestamp, string plugin)
    {
        // Deliberately does NOT touch _records or _output — a clear is not a capture, only a signal
        // for sinks (overlay hide) to act on.
        _outputPipeline.Enqueue(
            new CaptureRecord(timestamp, plugin, TriggerKind.Auto, "") { Kind = RecordKind.Cleared });
    }

    /// <summary>Starts the background drain loop that delivers queued records through
    /// <see cref="_outputPipeline"/>. Called once per run, after construction.</summary>
    internal void StartDraining(CancellationToken ct) => _outputPipeline.Start(ct);

    /// <summary>Flushes the outbox and disposes the composed sinks. Awaited before the run's summary
    /// prints, so every record emitted during the run reaches its sinks first.</summary>
    internal Task CompleteAndDrainAsync() => _outputPipeline.CompleteAndDrainAsync();

    public Task<string?> DumpFrameAsync(RoiRect? roi, string prefix, CancellationToken ct)
        => _dumpFrame?.Invoke(roi, prefix, ct) ?? Task.FromResult<string?>(null);

    public Task<OcrRegionResult?> ReadRoiAsync(RoiSubscription roi, CancellationToken ct)
        => _readRoi?.Invoke(roi, ct) ?? Task.FromResult<OcrRegionResult?>(null);

    public void Log(string message) => _output.WriteLine(message);

    public void LogVerbose(string message)
    {
        if (_verbose)
            _output.WriteLine(message);
    }
}
