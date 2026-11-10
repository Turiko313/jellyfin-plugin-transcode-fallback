using Jellyfin.Data.Enums;
using MediaBrowser.Model.Dlna;

namespace Jellyfin.Plugin.TranscodeFallback.Filters;

internal static class FallbackProfile
{
    public static DeviceProfile? Build(DeviceProfile source, bool preferHevc, bool downmix, out string codec)
    {
        var streaming = source.TranscodingProfiles.Where(p =>
            p.Type == DlnaProfileType.Video && p.Context == EncodingContext.Streaming).ToArray();
        codec = preferHevc && streaming.Any(p => ContainsCodec(p.VideoCodec, "hevc")) ? "hevc" : "h264";
        var selectedCodec = codec;
        var profiles = streaming.Where(p => ContainsCodec(p.VideoCodec, selectedCodec)).Select(p =>
        {
            var copy = new TranscodingProfile(p)
            {
                VideoCodec = selectedCodec,
                AudioCodec = "aac"
            };
            if (downmix) copy.MaxAudioChannels = "2";
            return copy;
        }).ToArray();

        // Never manufacture support for a codec or transport the client did not advertise.
        if (profiles.Length == 0) return null;

        return new DeviceProfile
        {
            Name = source.Name,
            Id = source.Id,
            MaxStreamingBitrate = source.MaxStreamingBitrate,
            MaxStaticBitrate = source.MaxStaticBitrate,
            MusicStreamingTranscodingBitrate = source.MusicStreamingTranscodingBitrate,
            MaxStaticMusicBitrate = source.MaxStaticMusicBitrate,
            DirectPlayProfiles = source.DirectPlayProfiles,
            TranscodingProfiles = profiles,
            ContainerProfiles = source.ContainerProfiles,
            CodecProfiles = source.CodecProfiles,
            SubtitleProfiles = source.SubtitleProfiles
        };
    }

    private static bool ContainsCodec(string value, string codec) => value.Split(',', StringSplitOptions.TrimEntries)
        .Contains(codec, StringComparer.OrdinalIgnoreCase);
}
