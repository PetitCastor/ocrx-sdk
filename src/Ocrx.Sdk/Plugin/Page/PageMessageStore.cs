using System.Text;
using System.Text.Json;

namespace Ocrx.Sdk;

/// <summary>
/// The page's current state as the plugin last posted it: the latest message of each type, in the
/// order those messages were sent, replayed to a page that opens later.
/// </summary>
/// <remarks>
/// The plugin side's copy, deliberately: the engine relays page messages without reading them and
/// keeps none, so the only process that can tell one message type from another is the plugin.
/// Item Tracker kept exactly this in its own window (<c>_latest</c>); this moves it into the SDK so
/// every plugin with a page gets it. Thread-safe: plugins post from tick loops and UI threads alike.
/// </remarks>
internal sealed class PageMessageStore
{
    private readonly Lock _gate = new();
    private readonly List<KeyValuePair<string, string>> _latest = [];

    /// <summary>
    /// Checks that <paramref name="json"/> may cross the relay — one JSON text within
    /// <see cref="PluginPage.MaxMessageBytes"/> — and returns its retention type: the top-level
    /// <c>"type"</c> string of an object, or the empty string for anything else.
    /// </summary>
    /// <exception cref="ArgumentException">Too long, or not JSON.</exception>
    public static string Validate(string json)
    {
        ArgumentNullException.ThrowIfNull(json);

        if (Encoding.UTF8.GetByteCount(json) > PluginPage.MaxMessageBytes)
            throw new ArgumentException(
                $"A page message is limited to {PluginPage.MaxMessageBytes} UTF-8 bytes.", nameof(json));

        try
        {
            // Checked here, at the sender, rather than left to the page: the bridge parses every
            // message, and a plugin bug surfaces far more legibly as this exception than as a
            // SyntaxError in a WebView console nobody has open.
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object
                   && root.TryGetProperty("type", out var type)
                   && type.ValueKind == JsonValueKind.String
                ? type.GetString()!
                : "";
        }
        catch (JsonException ex)
        {
            throw new ArgumentException($"A page message must be one JSON text: {ex.Message}", nameof(json), ex);
        }
    }

    /// <summary>
    /// Validates <paramref name="json"/> and keeps it as the latest of its type, moving that type to
    /// the end of the replay order. The type is <paramref name="type"/> when given, else the one
    /// <see cref="Validate"/> reads from the message; both name the same slots, so an explicit
    /// <c>"data"</c> replaces a message whose own <c>"type"</c> is <c>"data"</c>.
    /// </summary>
    /// <exception cref="ArgumentException">See <see cref="Validate"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// A new type beyond <see cref="PluginPage.MaxRetainedTypes"/>.
    /// </exception>
    public void Retain(string json, string? type = null)
    {
        var sniffed = Validate(json);
        type ??= sniffed;

        lock (_gate)
        {
            var index = _latest.FindIndex(entry => entry.Key == type);
            if (index >= 0)
                _latest.RemoveAt(index);
            else if (_latest.Count >= PluginPage.MaxRetainedTypes)
                throw new InvalidOperationException(
                    $"A plugin page keeps at most {PluginPage.MaxRetainedTypes} message types; \"{type}\" " +
                    "would be one more. Send one-shot messages with SendToPageAsync instead.");

            _latest.Add(new(type, json));
        }
    }

    /// <summary>The retained messages, oldest first: what a page that opens now must be sent.</summary>
    public IReadOnlyList<string> Snapshot()
    {
        lock (_gate)
            return _latest.Select(entry => entry.Value).ToArray();
    }
}
