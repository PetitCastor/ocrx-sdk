namespace Ocrx.Sdk.Forms;

/// <summary>A titled box around other fields. Groups do not nest.</summary>
public sealed record GroupField(string Id, string Label, IReadOnlyList<FormField> Fields)
    : FormField(Id, Label);
