namespace Ocrx.Sdk.Forms;

/// <summary>A read-only paragraph.</summary>
public sealed record HelpField(string Id, string Text) : FormField(Id, "");
