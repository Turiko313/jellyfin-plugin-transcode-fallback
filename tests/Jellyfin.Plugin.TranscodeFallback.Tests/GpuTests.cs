using Jellyfin.Plugin.TranscodeFallback.Configuration;
using Jellyfin.Plugin.TranscodeFallback.Filters;
using Jellyfin.Plugin.TranscodeFallback.Gpu;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Streaming;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Jellyfin.Plugin.TranscodeFallback.Tests;

public class GpuTests
{
    [Theory]
    [InlineData("-i \"/films/Hope (2026).mkv\" -codec:v:0 hevc_nvenc -codec:a:0 aac -f hls output.m3u8")]
    [InlineData("-c:v h264_nvenc -codec:a:0 aac")]
    [InlineData("-codec:v:0 copy -codec:a:0 copy")]
    [InlineData("-vcodec av1_nvenc")]
    [InlineData("-c:v hevc_cuvid -i input.mkv -codec:v:0 hevc_nvenc -codec:a:0 aac")]
    public void AllowsExplicitGpuOrCopy(string args) => GpuCommandGuard.Validate(args);

    [Theory]
    [InlineData("-codec:v:0 libx265")]
    [InlineData("-c:v libx264")]
    [InlineData("-c:v h264_qsv")]
    [InlineData("-c:v h264_nvenc -c:v:1 libx264")]
    [InlineData("-codec:a aac")]
    [InlineData("-c:v")]
    [InlineData("-i \"/films/-c:v hevc_nvenc\" -c:v libx265")]
    [InlineData("-i \"unclosed -c:v h264_nvenc")]
    [InlineData("-c:v hevc_cuvid -i input.mkv -c:v libx265")]
    [InlineData("-c:v hevc_nvenc -i input.mkv -c:a aac")]
    public void RejectsSoftwareMissingAndMalformedCommands(string args) =>
        Assert.Throws<InvalidOperationException>(() => GpuCommandGuard.Validate(args));

    [Theory]
    [InlineData(true, "-c:v libx265", false)]
    [InlineData(true, "-c:v h264_nvenc", true)]
    [InlineData(true, "-c:v hevc_nvenc -c:a aac", true)]
    [InlineData(true, "-c:v copy", true)]
    [InlineData(false, "-c:a aac", true)]
    public async Task ActualLaunchIsGuarded(bool video, string args, bool allowed)
    {
        var core = new Mock<ITranscodeManager>();
        core.Setup(c => c.StartFfMpeg(It.IsAny<StreamState>(), It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<Guid>(), It.IsAny<TranscodingJobType>(), It.IsAny<CancellationTokenSource>(), It.IsAny<string?>()))
            .Returns(Task.FromResult<TranscodingJob>(null!));
        var config = new Mock<IFallbackConfiguration>();
        config.SetupGet(c => c.Current).Returns(new PluginConfiguration());
        var wrapper = new GpuOnlyTranscodeManager(core.Object, config.Object, NullLogger<GpuOnlyTranscodeManager>.Instance);
        var state = new StreamState(Mock.Of<IMediaSourceManager>(), TranscodingJobType.Hls, core.Object)
        { Request = video ? new VideoRequestDto() : new StreamingRequestDto() };
        using var cancel = new CancellationTokenSource();
        if (allowed) await wrapper.StartFfMpeg(state, "unused", args, Guid.NewGuid(), TranscodingJobType.Hls, cancel);
        else await Assert.ThrowsAsync<InvalidOperationException>(() => wrapper.StartFfMpeg(state, "unused", args, Guid.NewGuid(), TranscodingJobType.Hls, cancel));
        Assert.Equal(allowed ? 1 : 0, core.Invocations.Count);
    }

    [Fact]
    public void AvailabilityRequiresSuccessfulRealProbeAndNvencSettings()
    {
        var options = new EncodingOptions { HardwareAccelerationType = HardwareAccelerationType.nvenc,
            EnableHardwareEncoding = true, AllowHevcEncoding = true };
        var config = new Mock<IServerConfigurationManager>(); config.Setup(c => c.GetConfiguration("encoding")).Returns(options);
        var encoder = new Mock<IMediaEncoder>(); encoder.Setup(e => e.SupportsEncoder(It.IsAny<string>())).Returns(true);
        var gpu = new NvencAvailability(config.Object, encoder.Object);
        Assert.False(gpu.CanEncode("hevc"));
        gpu.RecordProbe("hevc", true); gpu.RecordProbe("h264", true);
        Assert.True(gpu.CanEncode("hevc")); Assert.True(gpu.CanEncode("h264"));
        options.AllowHevcEncoding = false;
        Assert.False(gpu.CanEncode("hevc")); Assert.True(gpu.CanEncode("h264"));
        options.EnableHardwareEncoding = false;
        Assert.False(gpu.CanEncode("h264"));
        options.EnableHardwareEncoding = true; options.HardwareAccelerationType = HardwareAccelerationType.none;
        Assert.False(gpu.CanEncode("h264"));
    }

    [Fact]
    public void RegistrationPreservesCoreBehindGuard()
    {
        var core = Mock.Of<ITranscodeManager>();
        var services = new ServiceCollection();
        services.AddLogging(); services.AddSingleton(core);
        new PluginServiceRegistrator().RegisterServices(services, null!);
        using var provider = services.BuildServiceProvider();
        Assert.IsType<GpuOnlyTranscodeManager>(provider.GetRequiredService<ITranscodeManager>());
        Assert.Same(core, provider.GetRequiredKeyedService<ITranscodeManager>("TranscodeFallback.Core"));
    }
}
