using System.Diagnostics;
using Jellyfin.Plugin.TranscodeFallback.Filters;
using MediaBrowser.Controller.MediaEncoding;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.TranscodeFallback.Gpu;

public sealed class NvencProbeService(
    IMediaEncoder encoder,
    NvencAvailability availability,
    IFallbackConfiguration configuration,
    ILogger<NvencProbeService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Hosted services start before Jellyfin's RunStartupTasksAsync calls SetFFmpegPath.
        // Wait for its encoder discovery; never call SetFFmpegPath ourselves or race startup.
        var readyDeadline = Stopwatch.StartNew();
        while (readyDeadline.Elapsed < TimeSpan.FromSeconds(60)
            && (string.IsNullOrEmpty(encoder.EncoderPath)
                || !encoder.SupportsEncoder("h264_nvenc")))
            await Task.Delay(250, stoppingToken).ConfigureAwait(false);

        foreach (var codec in new[] { "hevc", "h264" })
        {
            var success = false;
            var preset = Math.Clamp(configuration.Current.InitialNvencPreset, 1, 5);
            try
            {
                var start = new ProcessStartInfo(encoder.EncoderPath)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true
                };
                // Two generated frames, no media read and no file written. Never a software encoder.
                foreach (var argument in new[]
                {
                    "-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i",
                    "color=c=black:s=320x240:r=5", "-frames:v", "2", "-an",
                    "-c:v", codec + "_nvenc", "-preset", $"p{preset}", "-f", "null", "-"
                }) start.ArgumentList.Add(argument);

                using var process = new Process { StartInfo = start };
                process.Start();
                var stderr = process.StandardError.ReadToEndAsync(stoppingToken);
                var stdout = process.StandardOutput.ReadToEndAsync(stoppingToken);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                try { await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false); }
                catch (OperationCanceledException)
                {
                    if (!process.HasExited) process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
                    throw;
                }
                await Task.WhenAll(stderr, stdout).ConfigureAwait(false);
                success = process.ExitCode == 0;
                logger.LogInformation("TranscodeFallback: startup probe {Codec}_nvenc preset=p{Preset} exit={ExitCode}", codec, preset, process.ExitCode);
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError("TranscodeFallback: startup probe {Codec}_nvenc failed ({ErrorType})", codec, error.GetType().Name);
            }
            availability.RecordProbe(codec, success);
        }
    }
}
