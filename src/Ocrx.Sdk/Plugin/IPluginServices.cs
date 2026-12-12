using Ocrx.Contracts;

namespace Ocrx.Sdk;

/// <summary>
/// Everything the host lends a plugin for the duration of a tick: where to emit, how to ask for a
/// debug frame, what the engine is, and where to log.
/// </summary>
/// <remarks>
/// An interface rather than a set of constructor callbacks because this is the seam a plugin's unit
/// tests substitute. Before it existed, a plugin's logic took an <c>Action&lt;CaptureRecord&gt;</c>,
/// a <see cref="ConsoleSink"/> and a <c>Func&lt;RoiRect?, string, Task&lt;string?&gt;&gt;</c> as
/// four separate parameters, and every test had to restate all four.
/// </remarks>
public interface IPluginServices
{
    /// <summary>
    /// Records one captured event. The host both keeps it for the end-of-run summary and prints it,
    /// which is why a plugin must not print the same thing itself.
    /// </summary>
    void Emit(CaptureRecord record);

    /// <summary>Signals that the tracked reading is no longer on screen. Fans to sinks (SINK-02);
    /// not counted as a capture, not printed as a capture block.</summary>
    /// <remarks>
    /// Default no-op for source and binary compatibility: existing plugin test doubles may implement
    /// an older SDK surface and know nothing about clear notifications.
    /// </remarks>
    void EmitCleared(DateTime timestamp, string plugin) { }

    /// <summary>
    /// Asks the engine to save its most recent frame as a PNG and hands back the absolute path, or
    /// null if the engine has not scanned a frame yet — or if debug dumps are switched off, which is
    /// the ordinary case. A null <paramref name="roi"/> dumps the whole frame.
    /// </summary>
    /// <remarks>
    /// The frame itself never crosses the process boundary; only the path the engine wrote it to
    /// does. That is what keeps a plugin from becoming a screenshot pipeline.
    /// </remarks>
    Task<string?> DumpFrameAsync(RoiRect? roi, string prefix, CancellationToken ct);

    /// <summary>
    /// Reads one region against the engine's most recent frame, outside the tick — the calibration
    /// counterpart to <see cref="DumpFrameAsync"/>. Null when the engine has not scanned a frame
    /// yet, and also when the services were built without a client to read through — which a
    /// plugin's own test harness can do, and which otherwise reads as an engine that never captures.
    /// </summary>
    /// <remarks>
    /// Nothing a plugin acts on should come from here: this is a second round-trip and may land on a
    /// different frame than the tick in hand, which is precisely the cross-frame mixing
    /// <see cref="TickData"/> exists to prevent. Use it to check a ROI constant, to probe a region
    /// that is not subscribed, or to answer "what does the engine see right now" in a diagnostic.
    /// </remarks>
    /// <exception cref="Ocrx.Contracts.RoiResultException">
    /// The engine flagged the region as failed, or it is a <see cref="RoiKind.Pixels"/> subscription,
    /// which has no OCR to return.
    /// </exception>
    Task<OcrRegionResult?> ReadRoiAsync(RoiSubscription roi, CancellationToken ct);

    /// <summary>
    /// Projects the plugin's editable settings into the engine's Settings panel, carrying the
    /// current values. Send one on connect and again whenever a value changes — the spec is a full
    /// idempotent replacement, so re-sending it is always safe. The engine renders one generic
    /// widget per <see cref="SettingsField"/> and never learns what a field means.
    /// </summary>
    /// <remarks>
    /// DEPRECATED in favour of a plugin-owned settings window (<see cref="IOcrxPlugin.HasSettingsWindow"/>)
    /// and removed in a later major release. Not marked <c>[Obsolete]</c>, so plugins that build with
    /// warnings as errors keep compiling.
    /// <para>
    /// Best-effort by design: with no live session (the plugin is between connects) the call is a
    /// no-op, because the plugin re-publishes on the next <see cref="SessionEvent.Connected"/>. A
    /// default no-op implementation keeps older plugin test doubles — which know nothing about
    /// settings — compiling against this surface.
    /// </para>
    /// </remarks>
    Task PublishSettingsAsync(SettingsSpec spec, CancellationToken ct = default) => Task.CompletedTask;

    /// <summary>
    /// Replaces the plugin's whole ROI set on the live session, for a plugin whose regions move at
    /// runtime — a game setting that zooms the HUD, say. The engine applies it from its next scan;
    /// a tick already in flight still carries the old rects under the same ids.
    /// </summary>
    /// <remarks>
    /// The host reads <see cref="IOcrxPlugin.Rois"/> afresh on every connect, so a plugin that calls
    /// this must FIRST make <see cref="IOcrxPlugin.Rois"/> return the new set — swap in a fresh
    /// immutable list, since the host reads it from its own loop — or a reconnect resubscribes the
    /// old one. Keep the ids stable: only rects and scales should move, because a tick already in
    /// flight is matched against the current set by id. Concurrent calls are serialised on the wire
    /// in no particular order, so a plugin that can race itself should make its own calls sequential.
    /// Best-effort like <see cref="PublishSettingsAsync"/>: with no live session the call is a no-op,
    /// because the next connect sends <see cref="IOcrxPlugin.Rois"/>. A default no-op keeps older
    /// plugin test doubles compiling.
    /// </remarks>
    Task UpdateRoisAsync(IReadOnlyList<RoiSubscription> rois, CancellationToken ct = default) => Task.CompletedTask;

    /// <summary>
    /// Rebuilds the run's output sinks from <paramref name="config"/> and swaps them in live, so a
    /// settings change that alters an <c>"overlay"</c> (or any other) output takes effect with no
    /// process restart. Call it after mutating the plugin's <see cref="PluginConfig.Outputs"/> and
    /// persisting the file, from inside <see cref="IOcrxPlugin.OnApplySettings"/>.
    /// </summary>
    /// <remarks>
    /// The old sinks are disposed after the new ones are in place — the overlay window is torn down
    /// and a fresh one built to the new spec. Explicit sinks supplied through
    /// <see cref="PluginHostOptions.Sinks"/> still win over config, exactly as they do at startup.
    /// A default no-op keeps older test doubles compiling.
    /// </remarks>
    Task RebuildOutputsAsync(PluginConfig config, CancellationToken ct = default) => Task.CompletedTask;

    /// <summary>
    /// Sends <paramref name="json"/> to the plugin's page, where <c>ocrx.onMessage</c> handlers
    /// receive the parsed value, and keeps it as the page's current state of its type: the latest
    /// message of each top-level <c>"type"</c> is sent again to every page that opens later (first
    /// open, reload, pop-out, a page still open across a reconnect). Use it for state — the data the
    /// page draws, the settings in effect.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The type is the string value of the top-level <c>"type"</c> property when the message is a
    /// JSON object that has one; every other message shares one slot with the empty type. A new
    /// message of a type replaces the old one, and replays come in the order their messages were last
    /// sent. At most <see cref="PluginPage.MaxRetainedTypes"/> types are kept; a message of one more
    /// type throws <see cref="InvalidOperationException"/>, since a type per item would hold every
    /// item forever. One-shot replies belong in <see cref="SendToPageAsync"/>.
    /// </para>
    /// <para>
    /// Safe from any thread. Best-effort like <see cref="PublishSettingsAsync"/>: with no page open,
    /// or no live session, the message is kept and nothing is sent. The engine relays it without
    /// reading it. A default no-op keeps older test doubles compiling.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentException">
    /// <paramref name="json"/> is not one JSON text, or is longer than
    /// <see cref="PluginPage.MaxMessageBytes"/> in UTF-8.
    /// </exception>
    Task PostToPageAsync(string json, CancellationToken ct = default) => Task.CompletedTask;

    /// <summary>
    /// <see cref="PostToPageAsync(string, CancellationToken)"/> with the message's type given
    /// explicitly, for a plugin whose messages carry no top-level <c>"type"</c> (or should be kept
    /// under another one). The message is sent and kept exactly the same way; only the slot it
    /// replaces comes from <paramref name="type"/> instead of from the JSON.
    /// </summary>
    /// <remarks>
    /// Both overloads share the same slots and the same <see cref="PluginPage.MaxRetainedTypes"/>
    /// limit: <c>PostToPageAsync("data", json)</c> replaces a message posted earlier whose own
    /// <c>"type"</c> was <c>"data"</c>, and vice versa. The empty type is the slot untyped messages
    /// share. The page receives <paramref name="json"/> unchanged; the type is never added to it, so
    /// a message kept under <c>"a"</c> whose own JSON says <c>"type":"b"</c> stays in slot
    /// <c>"a"</c>, and a later plain post of a <c>"b"</c> message takes a second slot. Type first,
    /// then JSON: swapped arguments throw unless the type happens to be valid JSON itself. A
    /// default no-op keeps older test doubles compiling.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="type"/> is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// A new type beyond <see cref="PluginPage.MaxRetainedTypes"/>.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="json"/> is not one JSON text, or is longer than
    /// <see cref="PluginPage.MaxMessageBytes"/> in UTF-8.
    /// </exception>
    Task PostToPageAsync(string type, string json, CancellationToken ct = default) => Task.CompletedTask;

    /// <summary>
    /// Sends <paramref name="json"/> to the plugin's page now, without keeping it: a page that opens
    /// later never sees it. Use it for one-shot replies — the answer to a request the page just made.
    /// </summary>
    /// <remarks>
    /// Same checks, ordering and best-effort delivery as
    /// <see cref="PostToPageAsync(string, CancellationToken)"/>; a message sent
    /// while no page is open is lost. A default no-op keeps older test doubles compiling.
    /// </remarks>
    /// <exception cref="ArgumentException">
    /// <paramref name="json"/> is not one JSON text, or is longer than
    /// <see cref="PluginPage.MaxMessageBytes"/> in UTF-8.
    /// </exception>
    Task SendToPageAsync(string json, CancellationToken ct = default) => Task.CompletedTask;

    /// <summary>What is on the other end, as of the current connect.</summary>
    EngineInfo Engine { get; }

    /// <summary>Writes a line the user is meant to see.</summary>
    void Log(string message);

    /// <summary>
    /// Writes a line only when the run was started with <c>--verbose</c>. A no-op otherwise, so a
    /// plugin may call it on every tick.
    /// </summary>
    void LogVerbose(string message);
}
