namespace Ocrx.Sdk.Forms;

/// <summary>A text box; an edit is sent when the box loses focus or Enter is pressed.</summary>
public sealed record StringField(string Id, string Label, string Value, string? Description = null)
    : FormField(Id, Label, Description);
