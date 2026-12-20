using Jellyfin.Plugin.TranscodeFallback.Configuration;
using Jellyfin.Plugin.TranscodeFallback.Filters;
using Jellyfin.Plugin.TranscodeFallback.Gpu;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Streaming;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Jellyfin.Plugin.TranscodeFallback.Tests;

public class AdaptivePresetTests
{
    [Fact]
    public void RepeatedPresetChangesPreserveQuotedInputAndAvoidAccumulation()
    {
        var current = Arguments;
        for (var pass = 0; pass < 50; pass++)
        {
            var level = 1 + pass % 5;
            current = NvencPresetArguments.WithPreset(current, level);
            Assert.Equal(Arguments.Replace("hevc_nvenc -preset p1", $"hevc_nvenc -preset p{level}"), current);
            GpuCommandGuard.Validate(current);
        }
    }

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset now = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(int seconds) => now += TimeSpan.FromSeconds(seconds);
    }
    private sealed class Lease : IDisposable { public void Dispose() { } }
    private const string Arguments = "-preset input-decoder-preset -i \"/movies/a -preset p2.mkv\" -codec:v:0 hevc_nvenc -preset p1 -b:v 8000000 -vf \"scale_cuda=format=yuv420p\" -codec:a:0 aac -f hls -hls_segment_type mpegts \"/cache/test.m3u8\"";

    [Theory]
    [InlineData(5)] [InlineData(4)] [InlineData(3)] [InlineData(2)] [InlineData(1)]
    public void OnlyChangesOutputPresetAndRetainsGpu(int level)
    {
        var result = NvencPresetArguments.WithPreset(Arguments, level);
        Assert.Equal(Arguments.Replace("hevc_nvenc -preset p1", $"hevc_nvenc -preset p{level}"), result);
        GpuCommandGuard.Validate(result);
        Assert.True(NvencPresetArguments.IsMpegTsHls(result));
    }

    [Theory]
    [InlineData("-hls_segment_type fmp4")]
    [InlineData("-f mp4")]
    public void AmbiguousOutputDoesNotEnableHlsRestart(string extra)
    {
        var command = Arguments.Replace("mpegts", $"mpegts {extra}");
        Assert.False(NvencPresetArguments.IsMpegTsHls(command));
    }

    [Fact]
    public void CopyOverridingNvencCannotTriggerPresetChanges()
    {
        const string command = "-i in.mkv -c:v h264_nvenc -c:v:0 copy -f hls -hls_segment_type mpegts out.m3u8";
        GpuCommandGuard.Validate(command);
        Assert.Null(NvencPresetArguments.GetEncoder(command));
        Assert.Equal(command, NvencPresetArguments.WithPreset(command, 5));
    }

    [Fact]
    public void AddsMissingPresetAndLeavesRemuxAlone()
    {
        Assert.Equal("-preset p5 -c:v h264_nvenc -c:a aac", NvencPresetArguments.WithPreset("-c:v h264_nvenc -c:a aac", 5));
        Assert.Equal("-c:v copy -c:a copy", NvencPresetArguments.WithPreset("-c:v copy -c:a copy", 5));
        Assert.Throws<InvalidOperationException>(() => NvencPresetArguments.WithPreset("-c:v hevc_nvenc -preset", 5));
    }

    [Theory]
    [InlineData("normal")]
    [InlineData("paused")]
    [InlineData("buffered")]
    [InlineData("noDownload")]
    public void DoesNotConfuseThrottlingOrPauseWithOverload(string kind)
    {
        var clock = new Clock();
        var detector = new SlowEncodeDetector(clock.GetUtcNow(), 1.05, 15);
        for (var elapsed = 5; elapsed <= 90; elapsed += 5)
        {
            clock.Advance(5);
            var encoded = TimeSpan.FromSeconds(kind == "normal" ? elapsed * 4 : elapsed / 2.0).Ticks;
            var downloaded = kind == "noDownload" ? (long?)null : encoded - TimeSpan.FromSeconds(kind == "buffered" ? 60 : 3).Ticks;
            Assert.False(detector.Observe(clock.GetUtcNow(), encoded, downloaded, kind == "paused"));
        }
    }

    [Fact]
    public void RequiresSustainedSlowdownAndResetsWhenSpeedRecovers()
    {
        var clock = new Clock();
        var detector = new SlowEncodeDetector(clock.GetUtcNow(), 1.05, 15);
        for (var elapsed = 5; elapsed <= 25; elapsed += 5)
        {
            clock.Advance(5);
            Assert.False(detector.Observe(clock.GetUtcNow(), TimeSpan.FromSeconds(elapsed / 2.0).Ticks, 1, false));
        }
        clock.Advance(5);
        Assert.True(detector.Observe(clock.GetUtcNow(), TimeSpan.FromSeconds(15).Ticks, 1, false));
        clock.Advance(5);
        Assert.False(detector.Observe(clock.GetUtcNow(), TimeSpan.FromSeconds(25).Ticks, TimeSpan.FromSeconds(23).Ticks, false));
    }

    [Fact]
    public async Task RestartsExactlyOneLevelAtATimeAndStopsAtP1()
    {
        var config = new Mock<IFallbackConfiguration>(); config.SetupGet(c => c.Current).Returns(new PluginConfiguration());
        var core = new Mock<ITranscodeManager>(); var clock = new Clock();
        var manager = new AdaptivePresetManager(core.Object, config.Object, clock, NullLogger<AdaptivePresetManager>.Instance);
        var state = MakeState(core.Object);
        core.Setup(c => c.LockAsync("/cache/test.m3u8", It.IsAny<CancellationToken>())).Returns(new ValueTask<IDisposable>(new Lease()));
        TranscodingJob? currentJob = null;
        core.Setup(c => c.GetTranscodingJob("/cache/test.m3u8", TranscodingJobType.Hls)).Returns(() => currentJob);
        core.Setup(c => c.KillTranscodingJobs("tv", "session", It.IsAny<Func<string, bool>>()))
            .Callback<string, string?, Func<string, bool>>((device, session, delete) =>
            {
                Assert.True(delete("/cache/test.m3u8")); Assert.False(delete("/cache/someone-else.m3u8"));
                currentJob!.HasExited = true;
            }).Returns(Task.CompletedTask);
        for (var expected = 5; expected >= 1; expected--)
        {
            var plan = manager.Plan(state, "/cache/test.m3u8", Arguments, TranscodingJobType.Hls)!;
            Assert.True(plan.CanRestart); Assert.Equal(expected, plan.Level);
            Assert.Contains($"hevc_nvenc -preset p{expected}", plan.Arguments);
            currentJob = MakeJob(); manager.Track(plan, currentJob);
            for (var seconds = 5; seconds <= 35; seconds += 5)
            {
                clock.Advance(5);
                currentJob.TranscodingPositionTicks = TimeSpan.FromSeconds(seconds / 2.0).Ticks;
                currentJob.DownloadPositionTicks = 1;
                await manager.TickAsync(default);
            }
            Assert.Equal(expected > 1, currentJob.HasExited);
        }
        core.Verify(c => c.KillTranscodingJobs("tv", "session", It.IsAny<Func<string, bool>>()), Times.Exactly(4));
    }

    [Theory]
    [InlineData("fmp4")]
    [InlineData("live")]
    [InlineData("missingSession")]
    public void RestrictsAutomaticRestartToFileMpegTsHls(string reason)
    {
        var config = new Mock<IFallbackConfiguration>(); config.SetupGet(c => c.Current).Returns(new PluginConfiguration());
        var core = Mock.Of<ITranscodeManager>(); var state = MakeState(core);
        if (reason == "live") state.RunTimeTicks = null;
        if (reason == "missingSession") state.Request.PlaySessionId = null;
        var args = reason == "fmp4" ? Arguments.Replace("mpegts", "fmp4") : Arguments;
        var manager = new AdaptivePresetManager(core, config.Object, new Clock(), NullLogger<AdaptivePresetManager>.Instance);
        var plan = manager.Plan(state, "/cache/test.m3u8", args, TranscodingJobType.Hls)!;
        Assert.Equal(5, plan.Level); Assert.False(plan.CanRestart);
    }

    [Fact]
    public async Task WrapperLaunchesP5WithoutChangingBitrateOrCodec()
    {
        var config = new Mock<IFallbackConfiguration>(); config.SetupGet(c => c.Current).Returns(new PluginConfiguration());
        var core = new Mock<ITranscodeManager>();
        core.Setup(c => c.StartFfMpeg(It.IsAny<StreamState>(), "/cache/test.m3u8", It.IsAny<string>(), It.IsAny<Guid>(),
            TranscodingJobType.Hls, It.IsAny<CancellationTokenSource>(), It.IsAny<string?>())).ReturnsAsync(MakeJob());
        var manager = new AdaptivePresetManager(core.Object, config.Object, new Clock(), NullLogger<AdaptivePresetManager>.Instance);
        var wrapper = new GpuOnlyTranscodeManager(core.Object, config.Object, NullLogger<GpuOnlyTranscodeManager>.Instance, manager);
        using var cancel = new CancellationTokenSource();
        await wrapper.StartFfMpeg(MakeState(core.Object), "/cache/test.m3u8", Arguments, Guid.NewGuid(), TranscodingJobType.Hls, cancel);
        core.Verify(c => c.StartFfMpeg(It.IsAny<StreamState>(), "/cache/test.m3u8", Arguments.Replace("hevc_nvenc -preset p1", "hevc_nvenc -preset p5"),
            It.IsAny<Guid>(), TranscodingJobType.Hls, cancel, null), Times.Once);
    }

    private static StreamState MakeState(ITranscodeManager core) => new(Mock.Of<IMediaSourceManager>(), TranscodingJobType.Hls, core)
    {
        Request = new VideoRequestDto { PlaySessionId = "session", DeviceId = "tv" },
        RunTimeTicks = TimeSpan.FromHours(2).Ticks,
        MediaSource = new MediaSourceInfo { VideoType = VideoType.VideoFile }
    };

    [Theory]
    [InlineData("paused")]
    [InlineData("buffered")]
    [InlineData("replaced")]
    [InlineData("disabled")]
    public async Task RechecksSessionUnderTheHlsLockBeforeStoppingAnything(string change)
    {
        var settings = new PluginConfiguration();
        var config = new Mock<IFallbackConfiguration>(); config.SetupGet(c => c.Current).Returns(settings);
        var core = new Mock<ITranscodeManager>(); var clock = new Clock(); var job = MakeJob();
        var manager = new AdaptivePresetManager(core.Object, config.Object, clock, NullLogger<AdaptivePresetManager>.Instance);
        core.Setup(c => c.GetTranscodingJob(job.Path!, job.Type)).Returns(() => change == "replaced" ? MakeJob() : job);
        core.Setup(c => c.LockAsync(job.Path!, It.IsAny<CancellationToken>())).Callback(() =>
        {
            if (change == "paused") job.IsUserPaused = true;
            if (change == "buffered") job.TranscodingPositionTicks = job.DownloadPositionTicks + TimeSpan.FromSeconds(60).Ticks;
            if (change == "disabled") settings.EnableAdaptivePresets = false;
        }).Returns(new ValueTask<IDisposable>(new Lease()));
        manager.Track(manager.Plan(MakeState(core.Object), job.Path!, Arguments, TranscodingJobType.Hls)!, job);
        for (var seconds = 5; seconds <= 30; seconds += 5)
        {
            clock.Advance(5); job.TranscodingPositionTicks = TimeSpan.FromSeconds(seconds / 2.0).Ticks; job.DownloadPositionTicks = 1;
            await manager.TickAsync(default);
        }
        core.Verify(c => c.LockAsync(job.Path!, It.IsAny<CancellationToken>()), Times.Once);
        core.Verify(c => c.KillTranscodingJobs(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<Func<string, bool>>()), Times.Never);
    }

    [Fact]
    public async Task WaitsForActiveSegmentRequestAndDoesNotAffectAnotherSession()
    {
        var config = new Mock<IFallbackConfiguration>(); config.SetupGet(c => c.Current).Returns(new PluginConfiguration());
        var core = new Mock<ITranscodeManager>(); var clock = new Clock(); var job = MakeJob(); job.ActiveRequestCount = 1;
        core.Setup(c => c.GetTranscodingJob(job.Path!, job.Type)).Returns(job);
        core.Setup(c => c.LockAsync(job.Path!, It.IsAny<CancellationToken>())).Returns(new ValueTask<IDisposable>(new Lease()));
        core.Setup(c => c.KillTranscodingJobs("tv", "session", It.IsAny<Func<string, bool>>())).Returns(Task.CompletedTask);
        var manager = new AdaptivePresetManager(core.Object, config.Object, clock, NullLogger<AdaptivePresetManager>.Instance);
        var state = MakeState(core.Object);
        manager.Track(manager.Plan(state, job.Path!, Arguments, TranscodingJobType.Hls)!, job);
        for (var seconds = 5; seconds <= 25; seconds += 5)
        {
            clock.Advance(5); job.TranscodingPositionTicks = TimeSpan.FromSeconds(seconds / 2.0).Ticks; job.DownloadPositionTicks = 1;
            await manager.TickAsync(default);
        }
        clock.Advance(5); job.TranscodingPositionTicks = TimeSpan.FromSeconds(15).Ticks;
        var pending = manager.TickAsync(default);
        Assert.False(pending.IsCompleted);
        core.Verify(c => c.KillTranscodingJobs(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<Func<string, bool>>()), Times.Never);
        job.ActiveRequestCount = 0;
        await pending;
        state.Request.StartTimeTicks = TimeSpan.FromMinutes(20).Ticks;
        Assert.Equal(4, manager.Plan(state, job.Path!, Arguments, TranscodingJobType.Hls)!.Level);
        state.Request.PlaySessionId = "another-session";
        Assert.Equal(5, manager.Plan(state, job.Path!, Arguments, TranscodingJobType.Hls)!.Level);
    }
    private static TranscodingJob MakeJob() => new(NullLogger<TranscodingJob>.Instance)
    {
        Path = "/cache/test.m3u8", PlaySessionId = "session", DeviceId = "tv", Type = TranscodingJobType.Hls,
        ActiveRequestCount = 0
    };
}
