using System.Collections.Concurrent;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.TranscodeFallback.Gpu;

public interface INvencAvailability
{
    bool CanEncode(string codec);
}

public sealed class NvencAvailability(IServerConfigurationManager configuration, IMediaEncoder encoder) : INvencAvailability
{
    private readonly ConcurrentDictionary<string, bool> probes = new(StringComparer.Ordinal);

    public void RecordProbe(string codec, bool success) => probes[codec] = success;

    public bool CanEncode(string codec)
    {
        var options = (EncodingOptions)configuration.GetConfiguration("encoding");
        return codec is "hevc" or "h264"
            && options.HardwareAccelerationType == HardwareAccelerationType.nvenc
            && options.EnableHardwareEncoding
            && (codec != "hevc" || options.AllowHevcEncoding)
            && encoder.SupportsEncoder(codec + "_nvenc")
            && probes.TryGetValue(codec, out var success) && success;
    }
}
