namespace Ocrx.Sdk.Window;

/// <summary>A titled box around other fields. Groups do not nest.</summary>
[Obsolete(Obsoletion.Message, DiagnosticId = Obsoletion.DiagnosticId, UrlFormat = Obsoletion.Url)]
public sealed record GroupField(string Id, string Label, IReadOnlyList<SettingsField> Fields)
    : SettingsField(Id, Label);
