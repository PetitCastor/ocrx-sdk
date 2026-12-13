namespace Ocrx.Sdk.Forms;

/// <summary>
/// One entry of a settings form drawn by the SDK's HTML form (<c>ocrx-settings.js</c>, driven by
/// <see cref="SettingsPage"/>). <paramref name="Id"/> names the field in a <see cref="SettingsEdit"/> and
/// must be unique in the form. Only the records in this namespace are drawn.
/// </summary>
/// <remarks>
/// Not named <c>SettingsField</c>: SDK 2.x had a type of that name for the settings projection
/// removed in 3.0, and a plugin moving off it should get a compile error, not a silent rebinding.
/// </remarks>
public abstract record FormField(string Id, string Label, string? Description = null);
