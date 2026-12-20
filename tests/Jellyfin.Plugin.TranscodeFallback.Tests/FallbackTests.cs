using System.Security.Claims;
using Jellyfin.Api.Models.MediaInfoDtos;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.TranscodeFallback.Configuration;
using Jellyfin.Plugin.TranscodeFallback.Filters;
using Jellyfin.Plugin.TranscodeFallback.Gpu;
using MediaBrowser.Model.Dlna;
using MediaBrowser.Model.MediaInfo;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Jellyfin.Plugin.TranscodeFallback.Tests;

public class FallbackTests
{
    internal sealed class Setup
    {
        public PluginConfiguration Config { get; } = new();
        public Mock<IPlaybackScope> Scope { get; } = new();
        public Mock<INvencAvailability> Gpu { get; } = new();
        public PlaybackInfoDto Dto { get; } = new()
        {
            DeviceProfile = Profile(), EnableDirectPlay = false, EnableDirectStream = true,
            EnableTranscoding = true, AllowVideoStreamCopy = true, AllowAudioStreamCopy = true
        };
        public ActionExecutingContext Context { get; }
        public PlaybackFallbackFilter Filter { get; }
        public int Calls { get; private set; }
        public Setup(string name = "Utilisateur 1", string client = "Jellyfin Android TV")
        {
            var id = Guid.NewGuid();
            var http = new DefaultHttpContext();
            http.Request.Method = "POST";
            http.User = new ClaimsPrincipal(new ClaimsIdentity(new[]
            {
                new Claim("Jellyfin-UserId", id.ToString()), new Claim("Jellyfin-Client", client),
                new Claim("Jellyfin-DeviceId", "test-tv")
            }, "test"));
            var action = new ActionContext(http, new RouteData(), new ActionDescriptor
            {
                RouteValues = new Dictionary<string, string?> { ["controller"] = "MediaInfo", ["action"] = "GetPostedPlaybackInfo" }
            });
            Context = new ActionExecutingContext(action, new List<IFilterMetadata>(),
                new Dictionary<string, object?> { ["itemId"] = Guid.NewGuid(), ["playbackInfoDto"] = Dto }, new object());
            Scope.Setup(s => s.GetUserName(id)).Returns(name);
            Scope.Setup(s => s.IsOnDemandVideo(It.IsAny<Guid>())).Returns(true);
            Gpu.Setup(g => g.CanEncode(It.IsAny<string>())).Returns(true);
            var configuration = new Mock<IFallbackConfiguration>();
            configuration.SetupGet(c => c.Current).Returns(Config);
            Filter = new(configuration.Object, Scope.Object, Gpu.Object, NullLogger<PlaybackFallbackFilter>.Instance);
        }
        public Task Run() => Filter.OnActionExecutionAsync(Context, () =>
        {
            Calls++;
            return Task.FromResult(new ActionExecutedContext(Context, new List<IFilterMetadata>(), new object()));
        });
    }

    internal static DeviceProfile Profile() => new()
    {
        Name = "Android TV", MaxStreamingBitrate = 8_000_000,
        TranscodingProfiles = new[]
        {
            new TranscodingProfile { Type = DlnaProfileType.Video, Context = EncodingContext.Streaming,
                VideoCodec = "hevc,h264", AudioCodec = "aac,mp3", Container = "ts", Protocol = MediaStreamProtocol.hls, MaxAudioChannels = "6" }
        },
        SubtitleProfiles = new[] { new SubtitleProfile { Format = "srt", Method = SubtitleDeliveryMethod.External } }
    };

    [Theory]
    [InlineData("Jellyfin for Android TV", "JELLYFIN ANDROID TV", true)]
    [InlineData("Jellyfin Android TV", "jellyfin for android tv", true)]
    [InlineData("Jellyfin Android TV", "Jellyfin for Android TV Beta", false)]
    [InlineData("Jellyfin Web", "Jellyfin for Android TV", false)]
    [InlineData("Other TV", "Other TV", true)]
    public async Task MatchesOnlyExactNamesAndTheTwoAndroidTvAliases(string allowed, string client, bool expected)
    {
        var s = new Setup(client: client);
        s.Config.AllowedClientNames = [allowed];
        await s.Run();
        Assert.Equal(!expected, s.Dto.AllowVideoStreamCopy);
        Assert.Equal(1, s.Calls);
    }

    [Theory]
    [InlineData("Utilisateur 1")]
    [InlineData("Utilisateur 2")]
    [InlineData("Nouvel utilisateur")]
    public async Task FirstRetryForEveryUserFullyReencodesHevc(string name)
    {
        var s = new Setup(name);
        var original = s.Dto.DeviceProfile!;
        await s.Run();
        Assert.Equal(1, s.Calls);
        Assert.Null(s.Context.Result);
        Assert.False(s.Dto.EnableDirectPlay);
        Assert.False(s.Dto.EnableDirectStream);
        Assert.False(s.Dto.AllowVideoStreamCopy);
        Assert.False(s.Dto.AllowAudioStreamCopy);
        Assert.True(s.Dto.EnableTranscoding);
        var profile = s.Dto.DeviceProfile!;
        Assert.NotSame(original, profile);
        Assert.Equal("hevc", Assert.Single(profile.TranscodingProfiles).VideoCodec);
        Assert.Equal("aac", profile.TranscodingProfiles[0].AudioCodec);
        Assert.Equal("6", profile.TranscodingProfiles[0].MaxAudioChannels);
        Assert.Equal(8_000_000, profile.MaxStreamingBitrate);
        Assert.Same(original.SubtitleProfiles, profile.SubtitleProfiles);
        Assert.Equal("hevc,h264", original.TranscodingProfiles[0].VideoCodec);
        Assert.Equal("aac,mp3", original.TranscodingProfiles[0].AudioCodec);
        Assert.Null(s.Dto.MaxAudioChannels);
    }

    [Fact]
    public async Task RetryRequiresAnAdvertisedVideoAndAacPair()
    {
        var s = new Setup();
        var original = s.Dto.DeviceProfile!;
        var hevc = original.TranscodingProfiles[0];
        hevc.VideoCodec = "hevc";
        hevc.AudioCodec = "ac3";
        original.TranscodingProfiles = [hevc, new TranscodingProfile(hevc) { VideoCodec = "h264", AudioCodec = "mp3, AAC" }];
        await s.Run();
        var selected = Assert.Single(s.Dto.DeviceProfile!.TranscodingProfiles);
        Assert.Equal("h264", selected.VideoCodec);
        Assert.Equal("aac", selected.AudioCodec);
        Assert.Equal("ac3", hevc.AudioCodec);
        Assert.Equal(1, s.Calls);
    }

    [Theory]
    [InlineData("ac3")]
    [InlineData("")]
    public async Task MissingAacLeavesPlaybackToJellyfin(string audio)
    {
        var s = new Setup();
        var original = s.Dto.DeviceProfile!;
        original.TranscodingProfiles[0].AudioCodec = audio;
        await s.Run();
        Assert.Same(original, s.Dto.DeviceProfile);
        Assert.True(s.Dto.AllowVideoStreamCopy);
        Assert.Null(s.Context.Result);
        Assert.Equal(1, s.Calls);
    }

    [Theory]
    [InlineData("hevc", false, null, false, "h264")]
    [InlineData("h264", true, null, false, null)]
    [InlineData("hevc", false, "mkv", false, "hevc")]
    [InlineData("hevc", false, null, true, "hevc")]
    public async Task RespectsExplicitAndroidTvCodecExclusions(string codec, bool final, string? container, bool conditional, string? expected)
    {
        var s = new Setup();
        s.Dto.EnableDirectStream = !final;
        var original = s.Dto.DeviceProfile!;
        original.CodecProfiles = [new CodecProfile
        {
            Type = CodecType.Video, Codec = codec, Container = container,
            Conditions = [new ProfileCondition(ProfileConditionType.Equals, ProfileConditionValue.VideoProfile, "none")],
            ApplyConditions = conditional ? [new ProfileCondition(ProfileConditionType.Equals, ProfileConditionValue.VideoProfile, "high")] : []
        }];
        await s.Run();
        Assert.Equal(1, s.Calls);
        if (expected is null)
        {
            Assert.Same(original, s.Dto.DeviceProfile);
            Assert.True(s.Dto.AllowVideoStreamCopy);
            Assert.Null(s.Dto.MaxAudioChannels);
        }
        else
        {
            Assert.Equal(expected, Assert.Single(s.Dto.DeviceProfile!.TranscodingProfiles).VideoCodec);
        }
    }

    [Theory]
    [InlineData(1, 6)]
    [InlineData(6, 1)]
    [InlineData(null, 1)]
    public async Task StereoDownmixPreservesMonoLimits(int? body, int query)
    {
        var s = new Setup();
        s.Dto.EnableDirectStream = false;
        s.Dto.MaxAudioChannels = body;
        s.Context.ActionArguments["maxAudioChannels"] = query;
        var original = s.Dto.DeviceProfile!;
        original.TranscodingProfiles[0].MaxAudioChannels = "1";
        await s.Run();
        Assert.Equal(1, s.Dto.MaxAudioChannels);
        Assert.Equal(1, s.Context.ActionArguments["maxAudioChannels"]);
        Assert.Equal("1", Assert.Single(s.Dto.DeviceProfile!.TranscodingProfiles).MaxAudioChannels);
        Assert.NotSame(original, s.Dto.DeviceProfile);
    }

    [Fact]
    public async Task FinalRetryDoesNotRaiseProfileOnlyMonoLimit()
    {
        var s = new Setup();
        s.Dto.EnableDirectStream = false;
        s.Dto.DeviceProfile!.TranscodingProfiles[0].MaxAudioChannels = "1";
        await s.Run();
        Assert.Equal("1", Assert.Single(s.Dto.DeviceProfile!.TranscodingProfiles).MaxAudioChannels);
        Assert.False(s.Dto.AllowVideoStreamCopy);
    }

    [Fact]
    public async Task FinalRetryUsesH264AndStereo()
    {
        var s = new Setup(); s.Dto.EnableDirectStream = false;
        await s.Run();
        Assert.Equal("h264", Assert.Single(s.Dto.DeviceProfile!.TranscodingProfiles).VideoCodec);
        Assert.Equal("2", s.Dto.DeviceProfile.TranscodingProfiles[0].MaxAudioChannels);
        Assert.Equal(2, s.Dto.MaxAudioChannels);
        Assert.False(s.Dto.AllowVideoStreamCopy);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task UsesH264WhenHevcNotRequestedOrAvailable(bool prefer, bool available)
    {
        var s = new Setup(); s.Config.PreferHevcOnFirstRetry = prefer;
        s.Gpu.Setup(g => g.CanEncode("hevc")).Returns(available);
        await s.Run();
        Assert.Equal("h264", s.Dto.DeviceProfile!.TranscodingProfiles[0].VideoCodec);
    }

    [Theory]
    [InlineData("initial")]
    [InlineData("otherClient")]
    [InlineData("unauthenticated")]
    [InlineData("liveStream")]
    [InlineData("nonFile")]
    [InlineData("disabled")]
    [InlineData("noTranscode")]
    [InlineData("wrongDto")]
    [InlineData("restrictedUser")]
    [InlineData("restrictedDevice")]
    [InlineData("emptyClients")]
    [InlineData("noSupportedCodec")]
    public async Task LeavesOtherRequestsUnchanged(string reason)
    {
        var s = new Setup(client: reason == "otherClient" ? "Jellyfin Web" : "Jellyfin Android TV");
        var original = s.Dto.DeviceProfile;
        switch (reason)
        {
            case "initial": s.Dto.EnableDirectPlay = true; break;
            case "unauthenticated": s.Context.HttpContext.User = new ClaimsPrincipal(); break;
            case "liveStream": s.Dto.LiveStreamId = "live"; break;
            case "nonFile": s.Scope.Setup(v => v.IsOnDemandVideo(It.IsAny<Guid>())).Returns(false); break;
            case "disabled": s.Config.Enabled = false; break;
            case "noTranscode": s.Dto.EnableTranscoding = false; break;
            case "wrongDto": s.Context.ActionArguments["playbackInfoDto"] = new object(); break;
            case "restrictedUser": s.Config.AllowedUserNames = ["Another user"]; break;
            case "restrictedDevice": s.Config.AllowedDeviceIds = ["another-tv"]; break;
            case "emptyClients": s.Config.AllowedClientNames = []; break;
            case "noSupportedCodec": s.Dto.DeviceProfile!.TranscodingProfiles[0].VideoCodec = "vp9"; break;
        }
        await s.Run();
        Assert.Same(original, s.Dto.DeviceProfile);
        Assert.True(s.Dto.AllowVideoStreamCopy);
        Assert.Equal(1, s.Calls);
    }

    [Fact]
    public async Task QueryOverridesBodyAndIsAlsoRewritten()
    {
        var s = new Setup();
        s.Dto.EnableDirectPlay = true;
        s.Context.ActionArguments["enableDirectPlay"] = false;
        s.Context.ActionArguments["enableDirectStream"] = false;
        s.Context.ActionArguments["allowVideoStreamCopy"] = true;
        s.Context.ActionArguments["allowAudioStreamCopy"] = true;
        s.Context.ActionArguments["maxAudioChannels"] = 6;
        await s.Run();
        Assert.Equal(false, s.Context.ActionArguments["allowVideoStreamCopy"]);
        Assert.Equal(false, s.Context.ActionArguments["allowAudioStreamCopy"]);
        Assert.Equal(2, s.Context.ActionArguments["maxAudioChannels"]);
        Assert.Equal("h264", s.Dto.DeviceProfile!.TranscodingProfiles[0].VideoCodec);
    }

    [Fact]
    public async Task ExplicitQueryDisallowingTranscodingIsRespected()
    {
        var s = new Setup();
        s.Context.ActionArguments["enableTranscoding"] = false;
        await s.Run();
        Assert.True(s.Dto.AllowVideoStreamCopy);
    }

    [Fact]
    public async Task UnavailableGpuStopsBeforeController()
    {
        var s = new Setup(); s.Gpu.Setup(g => g.CanEncode(It.IsAny<string>())).Returns(false);
        await s.Run();
        Assert.Equal(503, Assert.IsType<ObjectResult>(s.Context.Result).StatusCode);
        Assert.Equal(0, s.Calls);
        Assert.True(s.Dto.AllowVideoStreamCopy);
    }

    [Fact]
    public async Task DoesNotSwallowOrRepeatControllerExceptions()
    {
        var s = new Setup(); var calls = 0;
        await Assert.ThrowsAsync<IOException>(() => s.Filter.OnActionExecutionAsync(s.Context, () =>
        {
            calls++;
            throw new IOException("controller failure");
        }));
        Assert.Equal(1, calls);
    }
}
