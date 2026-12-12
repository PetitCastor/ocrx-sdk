namespace Ocrx.Sdk.Window;

/// <summary>A read-only paragraph.</summary>
[Obsolete(Obsoletion.Message, DiagnosticId = Obsoletion.DiagnosticId, UrlFormat = Obsoletion.Url)]
public sealed record HelpField(string Id, string Text) : SettingsField(Id, "");
