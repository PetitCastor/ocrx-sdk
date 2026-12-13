using System.Reflection;

namespace Ocrx.Sdk;

/// <summary>
/// Helpers for a plugin that keeps its own settings in a local config file.
/// </summary>
public static class PluginSettings
{
    /// <summary>
    /// Seeds <paramref name="fileName"/> from the embedded resource into the plugin's folder under
    /// local app data on first run, then loads it.
    /// </summary>
    public static TConfig LoadLocalConfig<TConfig>(
        Assembly assembly,
        string resourceName,
        string pluginFolder,
        string fileName = "config.json")
        where TConfig : PluginConfig, new()
    {
        var path = ConfigSeed.EnsureInLocalAppData(assembly, resourceName, pluginFolder, fileName);
        return PluginConfig.Load<TConfig>(path);
    }
}
