using System.Net.Http.Json;
using System.Security.Claims;
using Jellyfin.Api.Models.MediaInfoDtos;
using Jellyfin.Plugin.TranscodeFallback.Configuration;
using Jellyfin.Plugin.TranscodeFallback.Filters;
using Jellyfin.Plugin.TranscodeFallback.Gpu;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace Jellyfin.Plugin.TranscodeFallback.Tests;

public class MvcIntegrationTests
{
    [Theory]
    [InlineData("Jellyfin Android TV", true, true, "hevc,h264", true)]
    [InlineData("Jellyfin Android TV", false, true, "hevc", false)]
    [InlineData("Jellyfin Android TV", false, false, "h264", false)]
    [InlineData("Jellyfin for Android TV", true, true, "hevc,h264", true)]
    [InlineData("Jellyfin for Android TV", false, true, "hevc", false)]
    [InlineData("Jellyfin for Android TV", false, false, "h264", false)]
    public async Task RunsThroughRealMvcBinding(string clientName, bool direct, bool stream, string codec, bool copy)
    {
        // Simulate the saved configuration of an existing 0.2.1 installation.
        var config = new Mock<IFallbackConfiguration>();
        config.SetupGet(c => c.Current).Returns(new PluginConfiguration { AllowedClientNames = ["Jellyfin Android TV"] });
        var scope = new Mock<IPlaybackScope>(); scope.Setup(s => s.GetUserName(It.IsAny<Guid>())).Returns("Any user");
        scope.Setup(s => s.IsOnDemandVideo(It.IsAny<Guid>())).Returns(true);
        var gpu = new Mock<INvencAvailability>(); gpu.Setup(g => g.CanEncode(It.IsAny<string>())).Returns(true);
        using var server = new TestServer(new WebHostBuilder().ConfigureServices(services =>
        {
            services.AddSingleton(config.Object); services.AddSingleton(scope.Object); services.AddSingleton(gpu.Object);
            services.AddScoped<PlaybackFallbackFilter>();
            services.AddControllers().AddApplicationPart(typeof(MediaInfoController).Assembly);
            services.PostConfigure<MvcOptions>(o => o.Filters.Add<PlaybackFallbackFilter>());
        }).Configure(app =>
        {
            app.Use(async (http, next) =>
            {
                http.User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                {
                    new Claim("Jellyfin-UserId", Guid.NewGuid().ToString()),
                    new Claim("Jellyfin-Client", clientName)
                }, "test"));
                await next();
            });
            app.UseRouting(); app.UseEndpoints(e => e.MapControllers());
        }));
        using var client = server.CreateClient();
        var response = await client.PostAsJsonAsync($"/Items/{Guid.NewGuid()}/PlaybackInfo?enableDirectPlay={direct}&enableDirectStream={stream}&allowVideoStreamCopy=true&allowAudioStreamCopy=true", new PlaybackInfoDto
        {
            DeviceProfile = FallbackTests.Profile(), EnableDirectPlay = true, EnableDirectStream = true,
            EnableTranscoding = true, AllowVideoStreamCopy = true, AllowAudioStreamCopy = true
        });
        response.EnsureSuccessStatusCode();
        var result = (await response.Content.ReadFromJsonAsync<PlaybackInfoDto>())!;
        Assert.Equal(copy, result.AllowVideoStreamCopy);
        Assert.Equal(copy, result.AllowAudioStreamCopy);
        Assert.Equal(codec, result.DeviceProfile!.TranscodingProfiles[0].VideoCodec);
    }
}

[ApiController]
public class MediaInfoController : ControllerBase
{
    // Same query-over-body precedence and argument names as Jellyfin v12.4.
    [HttpPost("Items/{itemId}/PlaybackInfo")]
    public ActionResult<PlaybackInfoDto> GetPostedPlaybackInfo([FromRoute] Guid itemId,
        [FromBody] PlaybackInfoDto playbackInfoDto,
        [FromQuery] bool? enableDirectPlay, [FromQuery] bool? enableDirectStream,
        [FromQuery] bool? allowVideoStreamCopy, [FromQuery] bool? allowAudioStreamCopy)
    {
        playbackInfoDto.EnableDirectPlay = enableDirectPlay ?? playbackInfoDto.EnableDirectPlay;
        playbackInfoDto.EnableDirectStream = enableDirectStream ?? playbackInfoDto.EnableDirectStream;
        playbackInfoDto.AllowVideoStreamCopy = allowVideoStreamCopy ?? playbackInfoDto.AllowVideoStreamCopy;
        playbackInfoDto.AllowAudioStreamCopy = allowAudioStreamCopy ?? playbackInfoDto.AllowAudioStreamCopy;
        return playbackInfoDto;
    }
}
