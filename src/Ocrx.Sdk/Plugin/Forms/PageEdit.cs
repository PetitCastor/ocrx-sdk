using System.Text.Json;

namespace Ocrx.Sdk.Forms;

/// <summary>
/// One <c>ocrx.settings.edit</c> message as the page sent it, not yet checked against the form.
/// <paramref name="Page"/> and <paramref name="Seq"/> are echoed back in the result so the page instance
/// that made the edit (the OCRX window or a pop-out) can tell its answer from another's.
/// </summary>
internal sealed record PageEdit(string? Page, long? Seq, string FieldId, JsonElement Value);
