namespace Ocrx.Sdk.Forms;

/// <summary>
/// One edit the user committed. <paramref name="Value"/> is a <see cref="string"/> for select and string
/// fields, a <see cref="bool"/> for toggles, an <see cref="int"/> for int fields and a <see cref="double"/>
/// for float fields. <see cref="SettingsPage"/> has already checked that the field exists, that the value
/// has that type, that a select value is one of its options and that a number is within the field's
/// <c>Min</c> and <c>Max</c>; everything else is the plugin's to validate.
/// </summary>
public sealed record SettingsEdit(string FieldId, object Value);
