using Jellyfin.Data.Enums;
using MediaBrowser.Model.Dlna;

namespace Jellyfin.Plugin.TranscodeFallback.Filters;

internal static class FallbackProfile
{
    public static DeviceProfile? Build(DeviceProfile source, bool preferHevc, bool downmix, out string codec)
    {
        var streaming = source.TranscodingProfiles.Where(p =>
            p.Type == DlnaProfileType.Video && p.Context == EncodingContext.Streaming
            && ContainsCodec(p.AudioCodec, "aac")).ToArray();

        // Android TV may still list H.264 in HLS when its AVC decoder is unavailable.
        // Leave conditional constraints to Jellyfin, which has the actual stream metadata.
        bool Supports(TranscodingProfile p, string video) =>
            ContainsCodec(p.VideoCodec, video) && !source.CodecProfiles.Any(rule =>
                rule.Type == CodecType.Video && rule.ApplyConditions.Length == 0
                && rule.ContainsAnyCodec(video, p.Container, p.Protocol == MediaStreamProtocol.hls)
                && rule.Conditions.Any(c => c.Property == ProfileConditionValue.VideoProfile
                    && c.Condition == ProfileConditionType.Equals
                    && string.Equals(c.Value, "none", StringComparison.OrdinalIgnoreCase)));

        codec = preferHevc && streaming.Any(p => Supports(p, "hevc")) ? "hevc" : "h264";
        var selectedCodec = codec;
        var profiles = streaming.Where(p => Supports(p, selectedCodec)).Select(p =>
        {
            var copy = new TranscodingProfile(p)
            {
                VideoCodec = selectedCodec,
                AudioCodec = "aac"
            };
            if (downmix)
                copy.MaxAudioChannels = int.TryParse(p.MaxAudioChannels, out var channels) && channels == 1 ? "1" : "2";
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
