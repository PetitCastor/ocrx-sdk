using Ocrx.Contracts;

namespace Ocrx.Sdk;

/// <summary>
/// The fixed parts of the plugin page contract: where the page ships, the bridge script it loads,
/// and the limits on the messages between the page and the plugin.
/// </summary>
/// <remarks>
/// A plugin with a page declares it with <see cref="IOcrxPlugin.HasPage"/> and ships
/// <c>view/index.html</c> (plus the files it references) beside its executable. The engine shows that
/// page inside its own window, or in a pop-out window, and relays messages both ways without reading
/// them: the page posts with <c>ocrx.post</c> and the plugin receives
/// <see cref="IOcrxPlugin.OnPageMessage"/>; the plugin answers with
/// <see cref="IPluginServices.PostToPageAsync(string, CancellationToken)"/> or
/// <see cref="IPluginServices.SendToPageAsync"/> and
/// the page receives <c>ocrx.onMessage</c>. The <see cref="BridgeFile"/> script, which hides how the
/// page is hosted, ships in the <c>Ocrx.Sdk</c> package and is copied to <c>view/</c> in the build
/// output of every project that references the package directly.
/// </remarks>
public static class PluginPage
{
    /// <summary>Folder, relative to the plugin's install directory, that holds the page.</summary>
    public const string AssetsFolder = "view";

    /// <summary>Entry document inside <see cref="AssetsFolder"/>.</summary>
    public const string EntryFile = "index.html";

    /// <summary>
    /// The bridge script inside <see cref="AssetsFolder"/>, supplied by the <c>Ocrx.Sdk</c> package.
    /// The page loads it with <c>&lt;script src="ocrx-page.js"&gt;&lt;/script&gt;</c> before its own
    /// scripts.
    /// </summary>
    public const string BridgeFile = "ocrx-page.js";

    /// <summary>
    /// Largest message, in UTF-8 bytes of its JSON text, in either direction
    /// (<see cref="WireLimits.MaxPageMessageBytes"/>).
    /// </summary>
    public const int MaxMessageBytes = WireLimits.MaxPageMessageBytes;

    /// <summary>
    /// Most message types <see cref="IPluginServices.PostToPageAsync(string, CancellationToken)"/>
    /// keeps for pages that open
    /// later.
    /// </summary>
    public const int MaxRetainedTypes = 32;

    /// <summary>
    /// Messages from the page that may wait for <see cref="IOcrxPlugin.OnPageMessage"/>; one more is
    /// dropped and logged.
    /// </summary>
    public const int MaxQueuedMessages = 256;
}
