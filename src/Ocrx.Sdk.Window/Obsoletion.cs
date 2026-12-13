namespace Ocrx.Sdk.Window;

/// <summary>
/// The one deprecation notice every public type of this package carries. The package is frozen: plugin
/// settings now live in the plugin's page, drawn by the SDK's HTML form, and the engine owns the pop-out
/// window, so nothing here has a remaining use. Removed in the next major SDK release.
/// </summary>
internal static class Obsoletion
{
    internal const string Message =
        "Ocrx.Sdk.Window is deprecated and will be removed in the next major SDK release. Show settings in "
        + "the plugin's page with Ocrx.Sdk.Forms.SettingsPage and the SDK's HTML form (view/ocrx-settings.js).";

    /// <summary>Its own id, so a plugin can silence this notice alone while it moves.</summary>
    internal const string DiagnosticId = "OCRX001";

    internal const string Url = "https://github.com/PetitCastor/ocrx-sdk/blob/master/docs/PLUGIN-AUTHORING.md#11-a-settings-page";
}
