using Jellyfin.Plugin.TranscodeFallback.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.TranscodeFallback;

public sealed class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    public static readonly Guid PluginId = new("6cae1c8f-d42b-4547-9d77-016426be481e");

    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer) => Instance = this;

    public static Plugin? Instance { get; private set; }

    public override Guid Id => PluginId;

    public override string Name => "Transcode Fallback";

    public override string Description =>
        "Reprise Android TV ; qualité NVENC P5 avec repli automatique P4 → P3 → P2 → P1 pour les fichiers HLS MPEG-TS trop lents.";

    public IEnumerable<PluginPageInfo> GetPages()
    {
        yield return new PluginPageInfo
        {
            Name = "transcodefallback",
            EmbeddedResourcePath = "Jellyfin.Plugin.TranscodeFallback.Configuration.configuration.html"
        };
    }
}
