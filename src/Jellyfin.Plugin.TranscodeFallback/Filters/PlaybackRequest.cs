using System.Reflection;
using MediaBrowser.Model.Dlna;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Jellyfin.Plugin.TranscodeFallback.Filters;

// Jellyfin.Api is supplied by the server, not distributed as a plugin dependency.
// Bind only the known public DTO shape, then let the real controller authorize and plan playback.
internal sealed class PlaybackRequest
{
    private readonly ActionExecutingContext context;
    private readonly object dto;
    private readonly Dictionary<string, PropertyInfo> properties;

    private PlaybackRequest(ActionExecutingContext context, object dto, Dictionary<string, PropertyInfo> properties)
    {
        this.context = context;
        this.dto = dto;
        this.properties = properties;
    }

    public static PlaybackRequest? Read(ActionExecutingContext context)
    {
        if (!context.ActionArguments.TryGetValue("playbackInfoDto", out var dto) || dto is null
            || dto.GetType().FullName != "Jellyfin.Api.Models.MediaInfoDtos.PlaybackInfoDto")
            return null;

        var expected = new Dictionary<string, Type>
        {
            ["DeviceProfile"] = typeof(DeviceProfile),
            ["EnableDirectPlay"] = typeof(bool?),
            ["EnableDirectStream"] = typeof(bool?),
            ["EnableTranscoding"] = typeof(bool?),
            ["AllowVideoStreamCopy"] = typeof(bool?),
            ["AllowAudioStreamCopy"] = typeof(bool?),
            ["MaxAudioChannels"] = typeof(int?),
            ["LiveStreamId"] = typeof(string)
        };
        var properties = new Dictionary<string, PropertyInfo>();
        foreach (var (name, type) in expected)
        {
            var property = dto.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public);
            if (property is null || !property.CanRead || !property.CanWrite || property.PropertyType != type)
                return null;
            properties[name] = property;
        }

        return new(context, dto, properties);
    }

    public DeviceProfile? Profile => properties["DeviceProfile"].GetValue(dto) as DeviceProfile;

    public bool? Flag(string name)
    {
        var argument = char.ToLowerInvariant(name[0]) + name[1..];
        if (context.ActionArguments.TryGetValue(argument, out var query) && query is bool boolean)
            return boolean;
        return properties[name].GetValue(dto) as bool?;
    }

    public bool HasLiveStream =>
        !string.IsNullOrEmpty(properties["LiveStreamId"].GetValue(dto) as string)
        || (context.ActionArguments.TryGetValue("liveStreamId", out var live) && !string.IsNullOrEmpty(live as string));

    public void Apply(DeviceProfile profile, bool downmix)
    {
        properties["DeviceProfile"].SetValue(dto, profile);
        foreach (var name in new[] { "EnableDirectPlay", "EnableDirectStream", "AllowVideoStreamCopy", "AllowAudioStreamCopy" })
        {
            properties[name].SetValue(dto, false);
            var argument = char.ToLowerInvariant(name[0]) + name[1..];
            if (context.ActionArguments.ContainsKey(argument)) context.ActionArguments[argument] = false;
        }

        if (downmix)
        {
            var property = properties["MaxAudioChannels"];
            var hasQuery = context.ActionArguments.TryGetValue("maxAudioChannels", out var query);
            var limit = property.GetValue(dto) is 1 || query is 1 ? 1 : 2;
            property.SetValue(dto, limit);
            if (hasQuery) context.ActionArguments["maxAudioChannels"] = limit;
        }
    }
}
