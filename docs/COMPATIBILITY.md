# Compatibility

OCRX 2 is a clean product and package break from everything published before it. There is no
supported source, package, executable, named-pipe, configuration, or installation-path
compatibility layer with any pre-2.0 release.

The protobuf wire contract is intentionally more stable: field numbers, service wire names, and
behavior remain unchanged unless a real protocol change requires otherwise. Generated C# types use
the `Ocrx.Contracts.Proto` namespace.

## Matrix

| Protocol | Engine | SDK train | Plugin train | Notes |
| --- | --- | --- | --- | --- |
| 1 | OCRX 2.0.x | `Ocrx.*` 2.0.x | OCRX plugins 2.0.x | First OCRX release; no compatibility with any pre-2.0 product. |
| 1 | OCRX 3.0.x | `Ocrx.*` 3.0.x | Plugins built on `Ocrx.Sdk` 3 | Settings mechanisms removed from the SDK and the wire (numbers reserved); protocol unchanged. |

Package, engine, and plugin versions move independently after 2.0.0. Compatibility is negotiated
by the protocol integer rather than by matching artifact versions.

## Rules

- All packages in this repository share one version and release together.
- SDK patch and minor releases are additive. A major release may require plugin source changes.
- Protocol `Current` changes only for a breaking wire-semantic change, never for additive fields,
  messages, enum values, or RPCs that proto3 peers can ignore safely.
- Protocol `Min` changes only when the engine deliberately drops an older protocol.
- When feasible, an engine supports N-1 for at least one released engine version before raising
  `Min`; security or correctness fixes may require a documented immediate break.
- Plugins should use SDK types rather than generated protobuf or gRPC types.

## Migrating to 3.0

SDK 3.0 removes the two older ways for a plugin to expose its settings: the settings projection
(the plugin described its fields and the engine drew a panel) and the settings window (the engine
showed a Settings button and the plugin opened a window of its own). Engine 3.0.1 and later draw
neither, so these APIs had no visible effect there. Settings now live on the plugin's page, drawn by
the SDK's HTML settings form: see [PLUGIN-AUTHORING.md §11](PLUGIN-AUTHORING.md#11-a-settings-page).

| Removed | Use instead |
| --- | --- |
| `IOcrxPlugin.OnApplySettings`, `ApplySettings`, `SettingsValue` | The edit callback of `Ocrx.Sdk.Forms.SettingsPage`, reached from `IOcrxPlugin.OnPageMessage` through `SettingsPage.HandleAsync`. It gets one typed `SettingsEdit` and answers `SettingsResult.Refresh` or `SettingsResult.Fail`. |
| `IPluginServices.PublishSettingsAsync`, `TrackSession.PublishSettingsAsync`, `SettingsSpec`, `SettingsField`, `SettingsOption`, `SettingsFieldType` | `SettingsPage.PublishAsync`, called from `IOcrxPlugin.OnConnectedAsync`, with fields from `Ocrx.Sdk.Forms` (`SelectField`, `ToggleField`, `IntField`, `FloatField`, `StringField`, `GroupField`, `HelpField`). |
| `PluginSettings.ApplyPersistRebuildAndPublishAsync` | In the edit callback: `PluginConfig.CloneForSettings`, change the clone, `IPluginServices.RebuildOutputsAsync`, then `PluginConfig.Save`. Paths already in the file stay as written. An edit that sets an output path (`SinkSpec.Path`) must make it absolute against the config file's folder before the rebuild, or the sink resolves it against the working directory. |
| `SettingsSpecFile`, `SettingsSpecFileAssert` (the shipped `settings-spec.json`) | Nothing. The form's fields come from code at run time and no file ships. |
| `FakePluginServices.Published` | `FakePluginServices.PageState` (what a page that opens now would receive) and `SentToPage`. |
| `IOcrxPlugin.HasSettingsWindow`, `IOcrxPlugin.OnOpenSettings`, the `CaptureClient.TrackAsync` overload taking `hasSettingsWindow` | `IOcrxPlugin.HasPage => true` and a `view/index.html`; OCRX shows the page in its own window. |
| The `Ocrx.Sdk.Window` package (`PluginWindowHost`, `SettingsForm` and its field types) | `SettingsPage` and the page above. Change `using Ocrx.Sdk.Window;` to `using Ocrx.Sdk.Forms;` and `SettingsField` to `FormField`; the field types keep their names. The package has no 3.x release; 2.12.0 stays on nuget.org. |

On the wire, `Hello.has_settings_window` (3), `TrackRequest.settings` (3),
`TrackResponse.apply_settings` (3) and `TrackResponse.open_settings` (5) are reserved and their
messages removed. Nothing that remains changed meaning, so the protocol stays 1 and mixed versions
keep working: a 3.x plugin skips what an older engine still sends, and an older plugin's spec or
flag is ignored by an engine built on 3.x. See [PROTOCOL.md](PROTOCOL.md#retired-in-30).

## Release checklist

1. Publish the matching `Ocrx.Contracts`, `Ocrx.Sdk`, `Ocrx.Sdk.Testing`,
   `Ocrx.Sdk.Overlay`, and `Ocrx.Plugin.Template` packages from `ocrx-sdk`. A release is an explicit
   dispatch of the **Release SDK** workflow from `master`, never a side effect of a merge:
   - Choose `bump` (`patch`, `minor` or `major`). The workflow derives `vX.Y.Z` from the latest
     stable `vX.Y.Z` tag: `minor` and `major` reset the lower components. Additive changes are a
     `minor`; a change that may require plugin source changes is a `major`.
   - `version_override` is optional and replaces the bump. It must be strict `X.Y.Z` (no `v`, no
     suffix) and strictly above the latest stable tag.
   - The run first checks that it is on the current `master` tip, then runs the whole `ci.yml` suite
     (tests, slopwatch, proto lint, template cold start, overlay portability, identity guard, release
     tooling) on that exact commit. Proto compatibility against `master` is a pull-request check
     only, since a release run is master itself. Only if all of it passes does the `nuget-release` environment ask for
     approval and the packages publish, followed by the tag and the GitHub release.
2. Build the private engine against the released `Ocrx.Contracts` package and publish the Windows
   binaries and Velopack feed through `ocrx-releases`.
3. Run plugin replay parity against that released engine binary before publishing the plugin.
4. If `ProtocolVersion.Current` or `Min` moved, update this matrix in the same SDK release.
