using Ocrx.Contracts;

namespace Ocrx.Sdk.Testing;

/// <summary>
/// An in-memory <see cref="IPluginServices"/> for a plugin's own unit tests: <see cref="Emit"/>
/// records rather than prints, <see cref="DumpFrameAsync"/> stubs a path under the OS temp
/// directory rather than touching a real engine, and <see cref="Log"/>/<see cref="LogVerbose"/>
/// capture lines a test can assert on instead of writing to a console no two parallel tests could
/// share.
/// </summary>
public sealed class FakePluginServices : IPluginServices
{
    private readonly List<string> _logs = [];
    private readonly List<string> _verboseLogs = [];
    private readonly List<string> _sentToPage = [];
    private readonly PageMessageStore _pageState = new();

    /// <summary>Every record a plugin under test handed to <see cref="Emit"/>, in order.</summary>
    public List<CaptureRecord> Emitted { get; } = [];

    /// <summary>Every clear a plugin under test handed to <see cref="EmitCleared"/>, in order.</summary>
    public List<CaptureRecord> Cleared { get; } = [];

    /// <summary>Every spec a plugin under test projected through <see cref="PublishSettingsAsync"/>,
    /// in order — for asserting it re-publishes after applying an edit.</summary>
    public List<SettingsSpec> Published { get; } = [];

    /// <summary>Every config a plugin under test asked to rebuild sinks from through
    /// <see cref="RebuildOutputsAsync"/>, in order.</summary>
    public List<PluginConfig> Rebuilt { get; } = [];

    /// <summary>Every ROI set a plugin under test pushed through <see cref="UpdateRoisAsync"/>, in
    /// order — for asserting it moved its regions.</summary>
    public List<IReadOnlyList<RoiSubscription>> UpdatedRois { get; } = [];

    /// <summary>
    /// Every message the plugin under test sent to its page, through
    /// <see cref="PostToPageAsync(string, CancellationToken)"/> and <see cref="SendToPageAsync"/>
    /// alike, in order — what an open
    /// page would have received.
    /// </summary>
    public IReadOnlyList<string> SentToPage
    {
        get { lock (_sentToPage) return _sentToPage.ToArray(); }
    }

    /// <summary>
    /// What a page that opened now would be sent: the latest message of each type posted through
    /// either <c>PostToPageAsync</c> overload, oldest first, exactly as the real host retains and
    /// replays them. One-shot
    /// <see cref="SendToPageAsync"/> messages never appear here.
    /// </summary>
    public IReadOnlyList<string> PageState => _pageState.Snapshot();

    /// <summary>
    /// Delivers <paramref name="json"/> to <paramref name="plugin"/> as a message from its page, the
    /// way the host does — through <see cref="IOcrxPlugin.OnPageMessage"/> with these services — and
    /// completes when the plugin has handled it. Read the answer from <see cref="SentToPage"/> or
    /// <see cref="PageState"/>.
    /// </summary>
    /// <remarks>
    /// The json is checked as the relay would check it (one JSON text within
    /// <see cref="PluginPage.MaxMessageBytes"/>), so a test cannot feed the plugin a message no page
    /// could send. Unlike the host, a throw from the plugin reaches the test rather than being logged.
    /// </remarks>
    /// <exception cref="ArgumentException">Not one JSON text, or too long.</exception>
    public Task SendPageMessageAsync(IOcrxPlugin plugin, string json, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        PageMessageStore.Validate(json);
        return plugin.OnPageMessage(json, this, ct);
    }

    /// <summary>Every line written through <see cref="Log"/>.</summary>
    public IReadOnlyList<string> Logs => _logs;

    /// <summary>Every line written through <see cref="LogVerbose"/> — captured regardless of a
    /// verbose flag, since there is no run configuration here to gate it on.</summary>
    public IReadOnlyList<string> VerboseLogs => _verboseLogs;

    /// <summary>What the plugin under test is told the engine is. Settable: a test asserting
    /// engine-version or scan-interval branches needs to shape this before running the plugin.</summary>
    public EngineInfo Engine { get; set; } = new(
        EngineVersion: "test-engine",
        NegotiatedProtocol: 1,
        FrameWidth: EngineDefaults.ReferenceWidth,
        FrameHeight: EngineDefaults.ReferenceHeight,
        ReplayMode: false,
        OcrLanguage: "en",
        ConnectedClients: [],
        ScanInterval: EngineDefaults.DefaultScanInterval);

    /// <summary>Overrides the stubbed <see cref="DumpFrameAsync"/> response. Null (the default)
    /// hands back a fabricated temp path without touching disk, matching debug dumps being switched
    /// off — the ordinary case for a unit test.</summary>
    public Func<RoiRect?, string, CancellationToken, Task<string?>>? DumpFrameHandler { get; set; }

    /// <summary>Overrides the stubbed <see cref="ReadRoiAsync"/> response. Null (the default)
    /// answers every calibration read with null, matching services built without a live client.</summary>
    public Func<RoiSubscription, CancellationToken, Task<OcrRegionResult?>>? ReadRoiHandler { get; set; }

    public void Emit(CaptureRecord record) => Emitted.Add(record);

    public void EmitCleared(DateTime timestamp, string plugin)
        => Cleared.Add(new CaptureRecord(timestamp, plugin, TriggerKind.Auto, "") { Kind = RecordKind.Cleared });

    public Task<string?> DumpFrameAsync(RoiRect? roi, string prefix, CancellationToken ct)
    {
        if (DumpFrameHandler is not null)
            return DumpFrameHandler(roi, prefix, ct);

        var path = Path.Combine(Path.GetTempPath(), $"{prefix}-{Guid.NewGuid():N}.png");
        return Task.FromResult<string?>(path);
    }

    public Task<OcrRegionResult?> ReadRoiAsync(RoiSubscription roi, CancellationToken ct)
        => ReadRoiHandler?.Invoke(roi, ct) ?? Task.FromResult<OcrRegionResult?>(null);

    public Task PublishSettingsAsync(SettingsSpec spec, CancellationToken ct = default)
    {
        Published.Add(spec);
        return Task.CompletedTask;
    }

    public Task RebuildOutputsAsync(PluginConfig config, CancellationToken ct = default)
    {
        Rebuilt.Add(config);
        return Task.CompletedTask;
    }

    public Task UpdateRoisAsync(IReadOnlyList<RoiSubscription> rois, CancellationToken ct = default)
    {
        UpdatedRois.Add(rois);
        return Task.CompletedTask;
    }

    public Task PostToPageAsync(string json, CancellationToken ct = default)
    {
        lock (_sentToPage)
        {
            _pageState.Retain(json);
            _sentToPage.Add(json);
        }

        return Task.CompletedTask;
    }

    public Task PostToPageAsync(string type, string json, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(type);
        lock (_sentToPage)
        {
            _pageState.Retain(json, type);
            _sentToPage.Add(json);
        }

        return Task.CompletedTask;
    }

    public Task SendToPageAsync(string json, CancellationToken ct = default)
    {
        PageMessageStore.Validate(json);
        lock (_sentToPage)
            _sentToPage.Add(json);

        return Task.CompletedTask;
    }

    public void Log(string message) => _logs.Add(message);

    public void LogVerbose(string message) => _verboseLogs.Add(message);
}
