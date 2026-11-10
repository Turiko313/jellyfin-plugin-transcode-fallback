using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.TranscodeFallback.Configuration;

public sealed class PluginConfiguration : BasePluginConfiguration
{
    public bool Enabled { get; set; } = true;

    // Empty means every authenticated user. This never grants playback permissions.
    public string[] AllowedUserNames { get; set; } = [];

    // Retry flags below are verified for this client. Other clients have different semantics.
    public string[] AllowedClientNames { get; set; } = ["Jellyfin Android TV"];

    public string[] AllowedDeviceIds { get; set; } = [];

    public bool PreferHevcOnFirstRetry { get; set; } = true;

    public bool DownmixOnFinalRetry { get; set; } = true;
}
