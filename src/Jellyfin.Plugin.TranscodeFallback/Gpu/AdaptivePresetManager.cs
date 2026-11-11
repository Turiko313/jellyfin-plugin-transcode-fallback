using Jellyfin.Plugin.TranscodeFallback.Filters;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Streaming;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.TranscodeFallback.Gpu;

public sealed record PresetPlan(string Arguments, int Level, string Key, bool CanRestart);

public sealed class AdaptivePresetManager(
    ITranscodeManager core,
    IFallbackConfiguration configuration,
    TimeProvider clock,
    ILogger<AdaptivePresetManager> logger)
{
    private sealed class Session(int level, DateTimeOffset now)
    {
        public int Level = level;
        public DateTimeOffset LastUsed = now;
    }
    private sealed record Watch(PresetPlan Plan, TranscodingJob Job, SlowEncodeDetector Detector);
    private readonly object gate = new();
    private readonly Dictionary<string, Session> sessions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Watch> watches = new(StringComparer.Ordinal);

    public PresetPlan? Plan(StreamState state, string path, string arguments, TranscodingJobType type)
    {
        var config = configuration.Current;
        if (!config.Enabled || !config.EnableAdaptivePresets || !state.IsOutputVideo
            || NvencPresetArguments.GetEncoder(arguments) is null) return null;
        var key = (state.Request.PlaySessionId ?? string.Empty) + "|" + path;
        int level;
        lock (gate)
        {
            foreach (var old in sessions.Where(p => clock.GetUtcNow() - p.Value.LastUsed > TimeSpan.FromHours(6)).Select(p => p.Key).ToArray())
                sessions.Remove(old);
            if (!sessions.TryGetValue(key, out var session)) sessions[key] = session = new(Math.Clamp(config.InitialNvencPreset, 1, 5), clock.GetUtcNow());
            session.Level = Math.Min(session.Level, Math.Clamp(config.InitialNvencPreset, 1, 5));
            session.LastUsed = clock.GetUtcNow();
            level = session.Level;
        }
        // MPEG-TS segments carry their own initialization headers. fMP4 clients can cache
        // an init segment that becomes incompatible when the preset changes; do not restart them.
        var canRestart = type == TranscodingJobType.Hls && NvencPresetArguments.IsMpegTsHls(arguments)
            && !string.IsNullOrEmpty(state.Request.PlaySessionId) && !string.IsNullOrEmpty(state.Request.DeviceId)
            && state.RunTimeTicks > 0 && state.MediaSource?.VideoType == VideoType.VideoFile
            && string.IsNullOrEmpty(state.Request.LiveStreamId) && path.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase);
        return new(NvencPresetArguments.WithPreset(arguments, level), level, key, canRestart);
    }

    public void Track(PresetPlan plan, TranscodingJob? job)
    {
        if (job is null || !plan.CanRestart || string.IsNullOrEmpty(job.Path)) return;
        var config = configuration.Current;
        lock (gate)
        {
            watches[job.Path] = new(plan, job, new(clock.GetUtcNow(),
                Math.Clamp(config.MinimumEncodeSpeed, 0.5, 2), Math.Clamp(config.SlowEncodeSeconds, 10, 120)));
        }
        logger.LogInformation("TranscodeFallback: NVENC p{Preset} adaptive monitoring armed; playSessionId={SessionId}", plan.Level, job.PlaySessionId);
    }

    public async Task TickAsync(CancellationToken cancellationToken)
    {
        Watch[] snapshot;
        lock (gate) snapshot = watches.Values.ToArray();
        foreach (var watch in snapshot)
        {
            if (watch.Job.HasExited) { Remove(watch); continue; }
            var config = configuration.Current;
            if (!config.Enabled || !config.EnableAdaptivePresets || watch.Plan.Level <= 1) continue;
            lock (gate)
            {
                if (sessions.TryGetValue(watch.Plan.Key, out var session)) session.LastUsed = clock.GetUtcNow();
            }
            if (watch.Detector.Observe(clock.GetUtcNow(), watch.Job.TranscodingPositionTicks,
                watch.Job.DownloadPositionTicks, watch.Job.IsUserPaused))
                await RestartOneStepAsync(watch, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task RestartOneStepAsync(Watch watch, CancellationToken cancellationToken)
    {
        var job = watch.Job;
        if (string.IsNullOrEmpty(job.Path) || string.IsNullOrEmpty(job.PlaySessionId) || string.IsNullOrEmpty(job.DeviceId)) return;
        using (await core.LockAsync(job.Path, cancellationToken).ConfigureAwait(false))
        {
            // Same lock and request-draining rule as Jellyfin's native HLS seek handler.
            var wait = System.Diagnostics.Stopwatch.StartNew();
            while (job.ActiveRequestCount > 0 && !job.HasExited && wait.Elapsed < TimeSpan.FromSeconds(5))
                await Task.Delay(100, cancellationToken).ConfigureAwait(false);
            if (job.HasExited || job.IsUserPaused || job.ActiveRequestCount > 0
                || !ReferenceEquals(core.GetTranscodingJob(job.Path, job.Type), job)
                || job.TranscodingPositionTicks - job.DownloadPositionTicks >= TimeSpan.FromSeconds(20).Ticks
                || !configuration.Current.Enabled || !configuration.Current.EnableAdaptivePresets) return;
            lock (gate)
            {
                if (!sessions.TryGetValue(watch.Plan.Key, out var session) || session.Level != watch.Plan.Level) return;
                session.Level = watch.Plan.Level - 1;
            }
            logger.LogWarning("TranscodeFallback: sustained slow encode; restarting HLS p{From} -> p{To}; playSessionId={SessionId}",
                watch.Plan.Level, watch.Plan.Level - 1, job.PlaySessionId);
            // Delete only this job's generated segments through Jellyfin's own cleanup.
            // The next HLS request recreates FFmpeg at the requested segment/position.
            // No Play command is sent: a user who stopped playback is never restarted.
            await core.KillTranscodingJobs(job.DeviceId, job.PlaySessionId,
                path => string.Equals(path, job.Path, StringComparison.Ordinal)).ConfigureAwait(false);
            Remove(watch);
        }
    }

    private void Remove(Watch watch)
    {
        lock (gate)
            if (watch.Job.Path is { } path && watches.TryGetValue(path, out var current) && ReferenceEquals(current, watch))
                watches.Remove(path);
    }
}
