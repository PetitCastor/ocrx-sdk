namespace Ocrx.Sdk.Forms;

/// <summary>
/// Everything that makes a form undrawable, checked before it is sent to the page: duplicate ids, nested
/// groups, a step that is not positive, and a slider whose range is not a whole number of steps (so every
/// position is a value the plugin can name). Moved from the WinForms form of <c>Ocrx.Sdk.Window</c>.
/// </summary>
internal static class FormFields
{
    /// <exception cref="ArgumentException">The form cannot be drawn; the message says why.</exception>
    internal static void Validate(IReadOnlyList<FormField> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in fields) ValidateField(field, ids, inGroup: false);
    }

    private static void ValidateField(FormField field, HashSet<string> ids, bool inGroup)
    {
        switch (field)
        {
            case null:
                throw new ArgumentException("A form field is null.");
            case GroupField group:
                if (inGroup) throw new ArgumentException($"Group {group.Id}: groups do not nest.");
                foreach (var child in group.Fields) ValidateField(child, ids, inGroup: true);
                break;
            case HelpField:
                break;
            case IntField i:
                NewId(ids, i.Id);
                ValidateNumber(i.Id, i.Min, i.Max, i.Step);
                break;
            case FloatField f:
                NewId(ids, f.Id);
                // JSON has no NaN or infinity, so the page could never be sent such a field.
                if (!double.IsFinite(f.Value) || f.Min is { } fl && !double.IsFinite(fl)
                    || f.Max is { } fh && !double.IsFinite(fh))
                    throw new ArgumentException($"Field {f.Id}: Value, Min and Max must be finite numbers.");
                ValidateNumber(f.Id, f.Min, f.Max, f.Step);
                break;
            case SelectField or ToggleField or StringField:
                NewId(ids, field.Id);
                break;
            default:
                throw new ArgumentException($"Unsupported field type {field.GetType().Name}.");
        }
    }

    private static void NewId(HashSet<string> ids, string id)
    {
        if (string.IsNullOrEmpty(id)) throw new ArgumentException("A field id is empty.");
        if (!ids.Add(id)) throw new ArgumentException($"Duplicate field id {id}.");
    }

    /// <summary>The editable field named <paramref name="id"/>, inside a group or not; null when there is none.</summary>
    internal static FormField? FindEditable(IReadOnlyList<FormField> fields, string id)
    {
        foreach (var field in fields)
        {
            switch (field)
            {
                case GroupField group:
                    if (FindEditable(group.Fields, id) is { } inner) return inner;
                    break;
                case HelpField:
                    break;
                default:
                    if (field.Id == id) return field;
                    break;
            }
        }

        return null;
    }

    private static void ValidateNumber(string id, double? min, double? max, double step)
    {
        if (!(step > 0) || !double.IsFinite(step)) throw new ArgumentException($"Field {id}: Step must be above 0.");
        if (min is not { } low || max is not { } high) return;

        if (high <= low) throw new ArgumentException($"Field {id}: Max must be above Min.");

        var steps = (high - low) / step;
        if (Math.Abs(steps - Math.Round(steps)) > 1e-6)
            throw new ArgumentException($"Field {id}: Max - Min must be a whole number of Steps.");
    }
}
