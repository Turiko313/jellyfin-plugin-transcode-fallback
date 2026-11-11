using Jellyfin.Plugin.TranscodeFallback.Filters;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Streaming;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.TranscodeFallback.Gpu;

public sealed class GpuOnlyTranscodeManager(
    ITranscodeManager inner,
    IFallbackConfiguration configuration,
    ILogger<GpuOnlyTranscodeManager> logger,
    AdaptivePresetManager? presets = null) : ITranscodeManager
{
    public async Task<TranscodingJob> StartFfMpeg(StreamState state, string outputPath, string commandLineArguments,
        Guid userId, TranscodingJobType transcodingJobType, CancellationTokenSource cancellationTokenSource,
        string? workingDirectory = null)
    {
        if (configuration.Current.Enabled && state.IsOutputVideo)
        {
            try { GpuCommandGuard.Validate(commandLineArguments); }
            catch (InvalidOperationException)
            {
                logger.LogError("TranscodeFallback: refused a non-NVENC video command before FFmpeg launch; userId={UserId}", userId);
                throw;
            }
        }
        var plan = presets?.Plan(state, outputPath, commandLineArguments, transcodingJobType);
        var job = await inner.StartFfMpeg(state, outputPath, plan?.Arguments ?? commandLineArguments, userId, transcodingJobType,
            cancellationTokenSource, workingDirectory).ConfigureAwait(false);
        if (plan is not null) presets!.Track(plan, job);
        return job;
    }

    public TranscodingJob? GetTranscodingJob(string playSessionId) => inner.GetTranscodingJob(playSessionId);
    public TranscodingJob? GetTranscodingJob(string path, TranscodingJobType type) => inner.GetTranscodingJob(path, type);
    public void PingTranscodingJob(string playSessionId, bool? isUserPaused) => inner.PingTranscodingJob(playSessionId, isUserPaused);
    public Task KillTranscodingJobs(string deviceId, string? playSessionId, Func<string, bool> deleteFiles) =>
        inner.KillTranscodingJobs(deviceId, playSessionId, deleteFiles);
    public void ReportTranscodingProgress(TranscodingJob job, StreamState state, TimeSpan? transcodingPosition,
        float? framerate, double? percentComplete, long? bytesTranscoded, int? bitRate) =>
        inner.ReportTranscodingProgress(job, state, transcodingPosition, framerate, percentComplete, bytesTranscoded, bitRate);
    public TranscodingJob? OnTranscodeBeginRequest(string path, TranscodingJobType type) => inner.OnTranscodeBeginRequest(path, type);
    public void OnTranscodeEndRequest(TranscodingJob job) => inner.OnTranscodeEndRequest(job);
    public ValueTask<IDisposable> LockAsync(string outputPath, CancellationToken cancellationToken) => inner.LockAsync(outputPath, cancellationToken);
}
