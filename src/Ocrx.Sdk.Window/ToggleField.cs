namespace Ocrx.Sdk.Window;

/// <summary>A check box.</summary>
[Obsolete(Obsoletion.Message, DiagnosticId = Obsoletion.DiagnosticId, UrlFormat = Obsoletion.Url)]
public sealed record ToggleField(string Id, string Label, bool Value, string? Description = null)
    : SettingsField(Id, Label, Description);
