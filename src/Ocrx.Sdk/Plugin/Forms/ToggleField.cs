namespace Ocrx.Sdk.Forms;

/// <summary>A check box.</summary>
public sealed record ToggleField(string Id, string Label, bool Value, string? Description = null)
    : FormField(Id, Label, Description);
