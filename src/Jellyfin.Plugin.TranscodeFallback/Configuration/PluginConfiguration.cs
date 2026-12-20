using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.TranscodeFallback.Configuration;

public sealed class PluginConfiguration : BasePluginConfiguration
{
    public bool Enabled { get; set; } = true;

    // Empty means every authenticated user. This never grants playback permissions.
    public string[] AllowedUserNames { get; set; } = [];

    internal const string LegacyAndroidTv = "Jellyfin Android TV";
    internal const string AndroidTv = "Jellyfin for Android TV";

    public string[] AllowedClientNames { get; set; } = [LegacyAndroidTv, AndroidTv];

    public string[] AllowedDeviceIds { get; set; } = [];

    public bool PreferHevcOnFirstRetry { get; set; } = true;

    public bool DownmixOnFinalRetry { get; set; } = true;

    public bool EnableAdaptivePresets { get; set; } = true;

    public int InitialNvencPreset { get; set; } = 5;

    public double MinimumEncodeSpeed { get; set; } = 1.05;

    public int SlowEncodeSeconds { get; set; } = 15;
}
