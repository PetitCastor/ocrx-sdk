# Plugin settings

A plugin shows its settings on its own page inside the OCRX window. A plugin whose only UI is its
settings uses the SDK's HTML settings form as that page: it declares its fields in code
(`Ocrx.Sdk.Forms`), and `Ocrx.Sdk.Forms.SettingsPage` draws them, checks each edit and hands it to the
plugin to validate, apply and persist. The engine never sees a field or a value; the form travels as
ordinary page messages.

- How to build it: [PLUGIN-AUTHORING.md §11, "A settings page"](PLUGIN-AUTHORING.md#11-a-settings-page),
  on top of the page contract in [§10](PLUGIN-AUTHORING.md#10-a-page-in-the-ocrx-window).
- What the page messages look like on the wire: [PROTOCOL.md, "Plugin page"](PROTOCOL.md#plugin-page).

## Earlier mechanisms

SDK 2.x had two other ways, both removed in 3.0: the settings projection (`SettingsSpec` sent up,
`ApplySettings` sent down, for a panel the engine drew) and the settings window (`HasSettingsWindow`,
`OnOpenSettings` and the `Ocrx.Sdk.Window` package). [Migrating to 3.0](COMPATIBILITY.md#migrating-to-30)
lists each removed API and its replacement; [PROTOCOL.md](PROTOCOL.md#retired-in-30) lists the
reserved wire fields.
