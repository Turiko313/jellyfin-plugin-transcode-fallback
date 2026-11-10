using MediaBrowser.Model.Dlna;

// Public shape from Jellyfin v12.4. The production plugin binds the server's actual DTO.
namespace Jellyfin.Api.Models.MediaInfoDtos;

public class PlaybackInfoDto
{
    public DeviceProfile? DeviceProfile { get; set; }
    public bool? EnableDirectPlay { get; set; }
    public bool? EnableDirectStream { get; set; }
    public bool? EnableTranscoding { get; set; }
    public bool? AllowVideoStreamCopy { get; set; }
    public bool? AllowAudioStreamCopy { get; set; }
    public int? MaxAudioChannels { get; set; }
    public string? LiveStreamId { get; set; }
}
