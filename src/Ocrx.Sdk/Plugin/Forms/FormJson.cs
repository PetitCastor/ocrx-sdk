using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Ocrx.Sdk.Forms;

/// <summary>
/// The JSON the HTML form (<c>ocrx-settings.js</c>) and <see cref="SettingsPage"/> exchange over the page
/// channel. Written by hand rather than through serializer attributes so the wire shape is spelled out in
/// one place and cannot change when a record gains a property.
/// </summary>
internal static class FormJson
{
    /// <summary>Longest page instance id echoed back; a longer one is dropped, not truncated.</summary>
    internal const int MaxPageIdLength = 64;

    /// <summary>The top-level <c>"type"</c> of a JSON object message, or null for anything else.</summary>
    internal static string? ReadType(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object
                   && root.TryGetProperty("type", out var type)
                   && type.ValueKind == JsonValueKind.String
                ? type.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The edit in an <c>ocrx.settings.edit</c> message, or null when it names no field.</summary>
    internal static PageEdit? ReadEdit(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (!root.TryGetProperty("field", out var field) || field.ValueKind != JsonValueKind.String) return null;

        string? page = null;
        if (root.TryGetProperty("page", out var p) && p.ValueKind == JsonValueKind.String
            && p.GetString() is { Length: <= MaxPageIdLength } id)
            page = id;

        long? seq = null;
        if (root.TryGetProperty("seq", out var s) && s.ValueKind == JsonValueKind.Number && s.TryGetInt64(out var n))
            seq = n;

        var value = root.TryGetProperty("value", out var v) ? v.Clone() : default;
        return new PageEdit(page, seq, field.GetString()!, value);
    }

    /// <summary>
    /// Reads the value of an edit as the type <see cref="SettingsEdit.Value"/> promises for
    /// <paramref name="field"/>, inside the field's options or range. False with a message the page shows
    /// next to the field otherwise.
    /// </summary>
    internal static bool TryReadValue(FormField field, JsonElement element, out object value, out string error)
    {
        value = "";
        error = "";
        switch (field)
        {
            case SelectField select:
                if (element.ValueKind == JsonValueKind.String
                    && select.Options.Any(o => o.Value == element.GetString()))
                {
                    value = element.GetString()!;
                    return true;
                }

                error = "Choose one of the listed options.";
                return false;
            case StringField:
                if (element.ValueKind == JsonValueKind.String)
                {
                    value = element.GetString()!;
                    return true;
                }

                break;
            case ToggleField:
                if (element.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    value = element.GetBoolean();
                    return true;
                }

                break;
            case IntField i:
                if (element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out var whole))
                {
                    if (!InRange(whole, i.Min, i.Max, out error)) return false;
                    value = whole;
                    return true;
                }

                error = "Enter a whole number.";
                return false;
            case FloatField f:
                if (element.ValueKind == JsonValueKind.Number && element.TryGetDouble(out var number)
                    && double.IsFinite(number))
                {
                    if (!InRange(number, f.Min, f.Max, out error)) return false;
                    value = number;
                    return true;
                }

                error = "Enter a number.";
                return false;
        }

        error = "This value does not fit the setting.";
        return false;
    }

    private static bool InRange(double number, double? min, double? max, out string error)
    {
        error = "";
        if (min is { } low && number < low || max is { } high && number > high)
        {
            error = (min, max) switch
            {
                ({ } a, { } b) => $"Enter a value from {Format(a)} to {Format(b)}.",
                ({ } a, null) => $"Enter a value of at least {Format(a)}.",
                _ => $"Enter a value of at most {Format(max!.Value)}.",
            };
            return false;
        }

        return true;
    }

    private static string Format(double number) => number.ToString(CultureInfo.CurrentCulture);

    /// <summary>The kept <c>ocrx.settings.fields</c> message: what the form draws.</summary>
    internal static string Fields(IReadOnlyList<FormField> fields)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("type", SettingsPage.FieldsMessageType);
            WriteFieldList(writer, "fields", fields);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>The one-shot <c>ocrx.settings.result</c> message answering <paramref name="edit"/>.</summary>
    internal static string Result(PageEdit edit, string? error)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("type", SettingsPage.ResultMessageType);
            writer.WriteString("page", edit.Page);
            if (edit.Seq is { } seq) writer.WriteNumber("seq", seq);
            else writer.WriteNull("seq");
            writer.WriteString("field", edit.FieldId);
            writer.WriteString("error", error);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static void WriteFieldList(Utf8JsonWriter writer, string name, IReadOnlyList<FormField> fields)
    {
        writer.WriteStartArray(name);
        foreach (var field in fields) WriteField(writer, field);
        writer.WriteEndArray();
    }

    private static void WriteField(Utf8JsonWriter writer, FormField field)
    {
        writer.WriteStartObject();
        switch (field)
        {
            case GroupField group:
                writer.WriteString("kind", "group");
                writer.WriteString("id", group.Id);
                writer.WriteString("label", group.Label);
                WriteFieldList(writer, "fields", group.Fields);
                break;
            case HelpField help:
                writer.WriteString("kind", "help");
                writer.WriteString("id", help.Id);
                writer.WriteString("text", help.Text);
                break;
            case SelectField select:
                WriteCommon(writer, "select", field);
                writer.WriteString("value", select.Value);
                writer.WriteStartArray("options");
                foreach (var option in select.Options)
                {
                    writer.WriteStartObject();
                    writer.WriteString("value", option.Value);
                    writer.WriteString("label", option.Label);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                break;
            case ToggleField toggle:
                WriteCommon(writer, "toggle", field);
                writer.WriteBoolean("value", toggle.Value);
                break;
            case StringField text:
                WriteCommon(writer, "string", field);
                writer.WriteString("value", text.Value);
                break;
            case IntField i:
                WriteCommon(writer, "int", field);
                writer.WriteNumber("value", i.Value);
                WriteRange(writer, i.Min, i.Max, i.Step, i.Unit);
                break;
            case FloatField f:
                WriteCommon(writer, "float", field);
                writer.WriteNumber("value", f.Value);
                WriteRange(writer, f.Min, f.Max, f.Step, f.Unit);
                break;
            default:
                throw new ArgumentException($"Unsupported field type {field.GetType().Name}.");
        }

        writer.WriteEndObject();
    }

    private static void WriteCommon(Utf8JsonWriter writer, string kind, FormField field)
    {
        writer.WriteString("kind", kind);
        writer.WriteString("id", field.Id);
        writer.WriteString("label", field.Label);
        writer.WriteString("description", field.Description);
    }

    private static void WriteRange(Utf8JsonWriter writer, double? min, double? max, double step, string? unit)
    {
        if (min is { } low) writer.WriteNumber("min", low);
        else writer.WriteNull("min");
        if (max is { } high) writer.WriteNumber("max", high);
        else writer.WriteNull("max");
        writer.WriteNumber("step", step);
        writer.WriteString("unit", unit);
    }
}
