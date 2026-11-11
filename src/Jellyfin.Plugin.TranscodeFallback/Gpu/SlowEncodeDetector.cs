namespace Jellyfin.Plugin.TranscodeFallback.Gpu;

// Recent media-time/wall-time slope, rather than FFmpeg's cumulative fps average.
public sealed class SlowEncodeDetector(DateTimeOffset started, double minimumSpeed, int slowSeconds)
{
    private DateTimeOffset? baselineTime;
    private long baselineTicks;
    private DateTimeOffset? slowSince;

    public bool Observe(DateTimeOffset now, long? encodedTicks, long? downloadedTicks, bool paused)
    {
        if (paused || encodedTicks is null || downloadedTicks is null || downloadedTicks <= 0
            || encodedTicks - downloadedTicks >= TimeSpan.FromSeconds(20).Ticks
            || now - started <= TimeSpan.FromSeconds(10))
        {
            Reset(now, encodedTicks);
            return false;
        }
        if (baselineTime is null || encodedTicks < baselineTicks) { Reset(now, encodedTicks); return false; }
        var elapsed = now - baselineTime.Value;
        if (elapsed < TimeSpan.FromSeconds(5)) return false;
        var speed = (encodedTicks.Value - baselineTicks) / (double)elapsed.Ticks;
        baselineTime = now;
        baselineTicks = encodedTicks.Value;
        if (speed >= minimumSpeed) { slowSince = null; return false; }
        slowSince ??= now;
        return now - slowSince.Value >= TimeSpan.FromSeconds(slowSeconds);
    }

    private void Reset(DateTimeOffset now, long? encodedTicks)
    {
        baselineTime = encodedTicks.HasValue ? now : null;
        baselineTicks = encodedTicks ?? 0;
        slowSince = null;
    }
}
