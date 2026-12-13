# Capture protocol

The contract between the capture engine (one process, owns the screen and the OCR pipeline) and its
plugins (one process each, own their trackers). It is defined by `protos/capture.proto`; this
document states the parts of it that are agreements rather than message shapes — what a field means,
who is allowed to break what, and which guarantees a plugin may rely on.

Governance: `buf.yaml` at the repo root plus the `proto-guard` job in `.github/workflows/ci.yml`.
Every PR is linted and compared against `master` with `buf breaking` at `PACKAGE` level, so a
field or message cannot be deleted, renumbered or retyped without CI going red.

Public integration guidance lives in [`PLUGIN-AUTHORING.md`](PLUGIN-AUTHORING.md). Engine
implementation details remain private; the protocol source and compatibility rules remain public here.

## Transport

| | |
| --- | --- |
| Endpoint | Windows named pipe, default `OCRX.Engine` (`Ocrx.Contracts/PipeContract.cs`) |
| Override | engine `--pipe <name>` / `%LOCALAPPDATA%\OCRX\engine-config.json`; each plugin's `config.json` must match |
| Protocol | gRPC over HTTP/2, prior knowledge (`GrpcHost.cs:38` forces `HttpProtocols.Http2`) |
| Security | Plaintext. A pipe carries no TLS to negotiate with. The engine is a per-user process whose pipe is current-user-only, and the SDK dials with `PipeOptions.CurrentUserOnly`, so it refuses a pipe owned by anyone else. Engine and plugin must run at the same elevation |
| Connections | One channel per plugin process (`NamedPipeChannel.Create`), one `Track` stream per channel |

A pipe that nobody serves makes the dial *block* rather than fail, which is why the SDK bounds it
(`SocketsHttpHandler.ConnectTimeout`, 5 s) and why `CaptureClient.WaitForEngineAsync` polls
`GetStatus` instead of assuming a connect failure means "no engine".

## Handshake

```mermaid
sequenceDiagram
    participant P as Plugin (Ocrx.Sdk)
    participant E as Ocrx.Engine

    P->>E: GetStatus()
    E-->>P: StatusResponse(min_supported_protocol, max_supported_protocol, ...)
    Note over P: EnsureSupported — refuse before opening a stream

    P->>E: Track: Hello(client_name, protocol_version = v)
    alt v within [Min, Current]
        E-->>P: HelloAck(negotiated = min(v, Current), engine_version, frame_w/h, replay_mode)
        P->>E: RoiSetUpdate(rois)
        loop every scanned frame
            E-->>P: TickResult
        end
        E-->>P: StreamEnd
        P->>E: half-close Track request stream
    else v outside the engine's range
        E-->>P: FAILED_PRECONDITION + trailers<br/>ocrx-protocol-min / ocrx-protocol-max
        Note over P: ProtocolMismatchException — never retried
    end
```

Rules, both sides:

- **Hello first.** The handshake window closes at the first non-`Hello` message; a client that opens
  with a `RoiSetUpdate` is served ticks but never acknowledged (`CaptureGrpcService.cs:112`). A
  second `Hello` cannot renegotiate — the version is settled and the ack has already gone out.
- **`protocol_version = 0` means a pre-versioning client** and is read as 1.
- **The ack precedes every tick on the wire**, not merely by intent: it travels beside the tick
  channel, because a live client's channel evicts its *oldest* entry under pressure and the oldest
  entry would be the ack itself.
- **The SDK awaits the ack before subscribing** (`CaptureClient.TrackAsync`), so a refusal surfaces
  as the mismatch it is instead of as a failed write on the ROI update. A tick arriving before the
  ack, or an acknowledged version above what the client announced, is a peer bug →
  `SessionFaultedException`. No ack within 10 s → `TimeoutException` (retry the connect).
- **A stream that ends before the ack is not a fault.** That is an engine shutting down mid-connect;
  `Ticks` simply completes.
- **Rejection is not retryable.** Two running processes do not change version, so the SDK raises
  `ProtocolMismatchException` on the first answer rather than polling on.

## Plugin page

A plugin can supply an HTML page, its `view/` folder (entry `view/index.html`) beside its executable,
which the engine shows inside its own window or in a pop-out window. The engine hosts the page and
never draws plugin content. Messages between the page and the plugin go through the engine as an
**opaque relay**: it forwards each message's `json` string byte for byte and never parses, inspects,
rewrites or stores it.

| Direction | Message | Meaning |
| --- | --- | --- |
| Plugin to engine | `Hello.has_page = true` | The plugin has a page. `false` (what an older plugin sends) means no page and no relay. |
| Plugin to engine | `TrackRequest.plugin_to_page` (`PluginToPage { string json }`) | A message for the page. The engine delivers it to every open instance of the plugin's page and drops it when none is open; it keeps no copy. |
| Engine to plugin | `TrackResponse.page_to_plugin` (`PageToPlugin { string json }`) | A message the page posted. |
| Engine to plugin | `TrackResponse.page_opened` (`PageOpened {}`) | A page instance loaded and is listening. Sent on every load (first open, reload, pop-out) and once right after the handshake if a page is already showing. The plugin re-sends its current state. |

- **`json` is one UTF-8 JSON text**, at most `WireLimits.MaxPageMessageBytes` (1 MiB) in both
  directions. The SDK refuses to send a longer one and checks that it is JSON; the engine drops one
  over the cap instead of forwarding it. By convention it is an object with a string `"type"`.
- **The engine sends page messages only to a plugin that declared the flag.** Everything here is
  additive: an older plugin skips the unknown `oneof` arms, an older engine never sends them, and
  `protocol_version` is unchanged.
- **The SDK keeps the page's state, not the engine.** `IPluginServices.PostToPageAsync` retains the
  latest message of each type (its top-level `"type"`, or the type the plugin passes to the
  `PostToPageAsync(type, json)` overload), and the host replays them, oldest first, on every
  `PageOpened`; `SendToPageAsync` sends without retaining. Retained messages and live ones go through
  one gate, so a replay never puts an older copy on the wire after a newer one.
- **The SDK does not run page messages on the tick loop.** `TrackSession.Ticks` queues each
  `PageToPlugin` and keeps reading; `IOcrxPlugin.OnPageMessage` receives them one at a time, in
  order, on the thread pool. At most 256 wait; a further one is dropped and logged. `PageOpened`'s
  replay runs on the thread pool too.

### Page-side envelope

Between the page and the engine, `ocrx-page.js` (shipped in the `Ocrx.Sdk` package, see
[`PLUGIN-AUTHORING.md`](PLUGIN-AUTHORING.md#10-a-page-in-the-ocrx-window)) speaks one envelope: an
object whose string `ocrx` names its kind. The bridge finds its host as WebView2's `chrome.webview`
when the page has it (a pop-out window, or frames given WebView2's channel), and otherwise as the
parent window of the frame it runs in, accepting only messages whose `source` is that parent. The page
itself never sees the envelope.

| Direction | Envelope | Engine's part |
| --- | --- | --- |
| Page to engine | `{ "ocrx": "ready" }` | Once per load, after the bridge listens. Send the theme, then `PageOpened` to the plugin. |
| Page to engine | `{ "ocrx": "message", "json": "<text>" }` | Forward the `json` string as `PageToPlugin.json`, unread. |
| Engine to page | `{ "ocrx": "message", "json": "<text>" }` | Built from `PluginToPage.json`, written as a JSON string. |
| Engine to page | `{ "ocrx": "theme", "theme": "light" \| "dark" }` | The window's theme, on `ready` and whenever it changes. |

`json` is a string inside the envelope precisely so that the engine reads the envelope, never the
message: it unwraps one string and wraps another. The engine may also name the first theme in the page
URL (`index.html?ocrx-theme=dark`), so the first paint is already right. The bridge ignores an
envelope kind it does not know, as an older plugin ignores a new `oneof` arm.

## Retired in 3.0

SDK 3.0 removed two earlier settings mechanisms, both replaced by the plugin page and the SDK's HTML
settings form, which travel as ordinary page messages:

| Field | Was | Status |
| --- | --- | --- |
| `Hello.has_settings_window` (3) | The plugin could open its own settings window. | Reserved (number and name). |
| `TrackResponse.open_settings` (5, `OpenSettings`) | The user clicked the plugin's Settings button. | Reserved; message removed. |
| `TrackRequest.settings` (3, `SettingsSpec`) | The plugin's fields, for a panel the engine drew. | Reserved; message removed. |
| `TrackResponse.apply_settings` (3, `ApplySettings`) | The user's edits from that panel. | Reserved; message removed. |

`SettingsField`, `SettingsOption`, `SettingsFieldType` and `SettingsValue` went with them. The
numbers and names are never reused. A peer that still sends them breaks nothing: proto3 skips an
unknown field or `oneof` arm, so `protocol_version` is unchanged. Plugin-side migration:
[Migrating to 3.0](COMPATIBILITY.md#migrating-to-30).

## Version policy

One unsigned integer, `Ocrx.Contracts/ProtocolVersion.cs` (`Current`, `Min`; both 1 today). It is
independent of the assembly/package version — this is the go-plugin model: artifact versions say what
was built, the protocol version says what can talk to what.

- **Bump `Current` only for a breaking change in wire semantics**: a field's meaning changed, a
  required interaction was added or reordered, a value's interpretation changed.
- **Never bump for additive change.** New messages, new fields, new enum values, new RPCs are all
  invisible to an older peer by proto3 rules and are handled by the compatibility rules below.
- **Raise `Min` only to drop support** for a version the engine will no longer serve. That strands
  every plugin below it, deliberately and loudly (FAILED_PRECONDITION with the range in trailers).
- The engine advertises `[Min, Current]` on `GetStatus`; the SDK checks the range before opening a
  stream, and the negotiated version is `min(client, engine Current)` — exposed to the plugin as
  `TrackSession.NegotiatedProtocol`.

For which protocol/engine/SDK versions actually shipped together, and the release checklist for
recording a new one, see [`docs/COMPATIBILITY.md`](COMPATIBILITY.md).

## Compatibility rules

- **Unknown fields are preserved and ignored** (proto3). A newer engine may fill fields an older
  plugin has never heard of; nothing is dropped and nothing fails.
- **Unknown `oneof` arms are skipped, not treated as empty.** `TrackSession.Ticks` forwards only
  `MsgCase == Tick` and `continue`s past anything else, which is what makes adding a response kind an
  additive change. A plugin reading `response.Tick` unconditionally would see a default-constructed
  tick instead.
- **`RoiResultKind.ROI_RESULT_KIND_UNSPECIFIED` means "engine older than this field"** (or an error
  result), never "text". That is why `kind` is not a `RoiMode`: `RoiMode`'s zero is
  `ROI_MODE_TEXT`, so reusing it would make a pre-`kind` engine claim every result was text.
- **`RoiSpec.scale = 0` means "engine default"** (1.0, `WireLimits.NormalizeOcrScale`) because proto3
  cannot distinguish an unset double from 0. The engine reports what it actually applied in
  `RoiResult.effective_scale`, which is `> 0` on every successful result.
- **Check `RoiResult.error` first.** On an error result every payload field is unset, and an empty
  `text` is not the same as a successfully read empty panel. On the SDK side this is
  `TickData.Status` / `TryGetText`, whose `false` cannot be mistaken for a reading the way `""` can.
- **`StatusResponse.scan_interval_ms = 0` means "engine older than this field"**, not a zero-length
  cadence. The value is the interval the scan loop actually sleeps for, after the engine's own
  minimum clamp — so a plugin expressing a debounce in ticks reads it instead of assuming 250 ms.
  `EngineInfo.ScanInterval` falls back to `EngineDefaults.DefaultScanInterval` on the zero.
- **Active capture target (additive, `ProtocolVersion` unchanged).** `StatusResponse` fields 11-18
  (`active_source_kind`, `active_game_id`, `active_game_name`, `monitor_name`, `source_state`,
  `active_reference_width/height`, `capture_target_generation`) and `TickResult.capture_target_generation`
  (7) let a client with no catalog identity read the active source, its ROI reference space and detect
  a target switch. Every one is a proto3 default on an older engine: `UNSPECIFIED` kind/state and a
  0 reference or generation mean "not reported", never "whole monitor" or "0x0". The reference is the
  active game's declared one, or 2560x1440 for a whole monitor. SDK side: `EngineInfo.Target`
  (`CaptureTarget`) and `TickData.CaptureTargetGeneration`.

## Coordinate spaces

Two spaces travel the wire, and every rect field in `capture.proto` documents which one it is in.

| Space | Definition | Fields |
| --- | --- | --- |
| REFERENCE | 2560x1440, the resolution all ROIs are calibrated at (`RoiScaler`) | `RoiSpec.rect`, `DumpFrameRequest.roi` |
| FRAME | Actual capture pixels of the monitor | `RoiResult.frame_rect`, `TickResult.frame_width/height` |
| Crop | The upscaled OCR crop, origin at the ROI | `OcrWord.crop_rect` |

**The engine does all scaling** (`ScanLoop.ReadOneAsync`): a client declares reference-space ROIs and gets
back the frame-space rect that was actually read, after scaling and clamping. A plugin must never
re-scale a rect the engine reported — double-scaling produces coordinates that are wrong but
plausible. A reference ROI that cannot touch the frame at all is rejected per-ROI rather than
clamped to a meaningless sliver (`ScanLoop.EnsureRoiInFrame`).

## Tick atomicity

Everything a plugin needs for one decision arrives in one `TickResult` read from one frame. This is
structural, not conventional: all OCR in the engine happens in `ScanLoop`, one frame at a time, and
each client's ROI set is swapped whole rather than mutated, so a tick can never straddle two frames
or two subscriptions.

- Every ROI in the client's set at tick time is answered in that tick — success or per-ROI error.
- A failing ROI never removes another ROI's result, for that client or any other.
- A `ROI_MODE_PIXELS` payload is capped at 256 KiB (`WireLimits.MaxPixelBytes`). gRPC's 4 MiB receive
  limit applies to the whole `TickResult`, so an unbounded pixel ROI would sink the entire tick;
  oversized ROIs get a per-ROI error instead.
- `RoiSetUpdate` is a **full replacement** and idempotent. An empty set is a legitimate state
  (heartbeat-only client), not "not ready".
- `TickResult.manual` is read once per frame, so two plugins can never disagree about whether the
  hotkey fired on it.

## Backpressure and stream end

Each subscription has a bounded outbound channel of **4 ticks** (`ClientSubscription.cs:18`, ~1 s at the
default 250 ms cadence). The overflow policy depends on the frame source:

| Mode | Policy | Why |
| --- | --- | --- |
| Live | `DropOldest` | The freshest screen state is the only one worth acting on; a slow plugin must never stall the scan loop or the other plugins. |
| Replay | `Wait` | A dropped frame changes the outcome, and determinism is the whole point of a corpus run. |

A plugin that falls behind in live mode therefore sees a **frame-sequence gap in `frame_seq`**, never a stale
backlog — `frame_seq` is monotonic per scanned frame and is the only way to detect the drop.

Replay adds a start gate: the engine does not consume the corpus until at least one client has sent
a `RoiSetUpdate`, so a run cannot silently produce nothing. When the corpus is exhausted or the
engine shuts down, a current engine writes `StreamEnd` after every queued response. A current SDK
half-closes its request stream on receipt, then `Ticks` ends and a plugin runs its finalisers. This
ordered acknowledgement prevents the engine from tearing down the named pipe before the client has
observed the final replay result. The arm is additive: an older plugin skips it and still receives
the ordinary stream completion; a newer plugin against an older engine continues to use that legacy
completion path. A dropped pipe instead surfaces as `RpcException(Unavailable)`, and the plugin (or,
from TASK-07, the plugin host) decides whether to reconnect; the SDK deliberately has no reconnect
logic of its own, so a tracker's state machine cannot keep running across an engine restart it never
learned about.
