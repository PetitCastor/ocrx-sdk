namespace Ocrx.Sdk.Forms;

/// <summary>
/// One entry of a settings form drawn by the SDK's HTML form (<c>ocrx-settings.js</c>, driven by
/// <see cref="SettingsPage"/>). <paramref name="Id"/> names the field in a <see cref="SettingsEdit"/> and
/// must be unique in the form. Only the records in this namespace are drawn.
/// </summary>
/// <remarks>
/// Not named <c>SettingsField</c>: that name belongs to the engine-panel projection
/// (<see cref="Ocrx.Sdk.SettingsField"/>), and a file importing both namespaces could name neither.
/// </remarks>
public abstract record FormField(string Id, string Label, string? Description = null);
