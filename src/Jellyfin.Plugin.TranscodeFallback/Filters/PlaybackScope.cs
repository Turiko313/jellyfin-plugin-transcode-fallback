using Jellyfin.Plugin.TranscodeFallback.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.TranscodeFallback.Filters;

public interface IFallbackConfiguration
{
    PluginConfiguration Current { get; }
}

public sealed class FallbackConfiguration : IFallbackConfiguration
{
    public PluginConfiguration Current => Plugin.Instance?.Configuration ?? new() { Enabled = false };
}

public interface IPlaybackScope
{
    string? GetUserName(Guid userId);
    bool IsOnDemandVideo(Guid itemId);
}

public sealed class PlaybackScope(IUserManager users, ILibraryManager library) : IPlaybackScope
{
    public string? GetUserName(Guid userId) => users.GetUserById(userId)?.Username;

    public bool IsOnDemandVideo(Guid itemId) =>
        library.GetItemById<BaseItem>(itemId) is Video { VideoType: VideoType.VideoFile };
}
