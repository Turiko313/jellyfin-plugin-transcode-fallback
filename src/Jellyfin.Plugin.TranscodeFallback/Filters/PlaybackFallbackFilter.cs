using Jellyfin.Plugin.TranscodeFallback.Configuration;
using System.Security.Claims;
using Jellyfin.Plugin.TranscodeFallback.Gpu;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.TranscodeFallback.Filters;

public sealed class PlaybackFallbackFilter(
    IFallbackConfiguration configuration,
    IPlaybackScope scope,
    INvencAvailability gpu,
    ILogger<PlaybackFallbackFilter> logger) : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        try
        {
            ApplyFallback(context);
        }
        catch (Exception error)
        {
            // A plugin failure must not replace Jellyfin's normal playback/error handling.
            // Never log the request body, headers, stream URLs, tokens or exception message.
            logger.LogWarning("TranscodeFallback: adjustment skipped ({ErrorType})", error.GetType().Name);
        }

        if (context.Result is not null) return;
        // Exactly one normal execution; never retry or swallow the controller's exceptions.
        await next().ConfigureAwait(false);
    }

    private void ApplyFallback(ActionExecutingContext context)
    {
        var config = configuration.Current;
        if (!config.Enabled || !HttpMethods.IsPost(context.HttpContext.Request.Method)
            || !context.ActionDescriptor.RouteValues.TryGetValue("controller", out var controller) || controller != "MediaInfo"
            || !context.ActionDescriptor.RouteValues.TryGetValue("action", out var action) || action != "GetPostedPlaybackInfo")
            return;

        var user = context.HttpContext.User;
        if (user.Identity?.IsAuthenticated != true
            || !Guid.TryParse(Claim(user, "Jellyfin-UserId"), out var userId) || userId == Guid.Empty
            || config.AllowedClientNames is not { Length: > 0 }
            || !MatchesClient(config.AllowedClientNames, Claim(user, "Jellyfin-Client"))
            || !Matches(config.AllowedDeviceIds, Claim(user, "Jellyfin-DeviceId")))
            return;

        var username = scope.GetUserName(userId);
        if (username is null || !Matches(config.AllowedUserNames, username)) return;

        if (!context.ActionArguments.TryGetValue("itemId", out var item) || item is not Guid itemId
            || !scope.IsOnDemandVideo(itemId)) return;

        var request = PlaybackRequest.Read(context);
        if (request is null || request.HasLiveStream || request.Profile is not { } source
            || request.Flag("EnableDirectPlay") != false || request.Flag("EnableTranscoding") == false)
            return;

        // Android TV 0.19.10 and 0.20.2: retry 1 disables direct play; retry 2 also disables direct stream.
        // No stop-time heuristics, polling, cached failures, persistent blacklists or client commands.
        var finalRetry = request.Flag("EnableDirectStream") == false;
        var downmix = finalRetry && config.DownmixOnFinalRetry;
        var profile = FallbackProfile.Build(source,
            !finalRetry && config.PreferHevcOnFirstRetry && gpu.CanEncode("hevc"), downmix, out var codec);
        if (profile is null) return;

        if (!gpu.CanEncode(codec))
        {
            logger.LogError("TranscodeFallback: retry refused because {Codec}_nvenc is unavailable; software video encoding is forbidden", codec);
            context.Result = new ObjectResult(new ProblemDetails
            {
                Status = StatusCodes.Status503ServiceUnavailable,
                Title = "NVENC indisponible",
                Detail = "Le réencodage vidéo exige le GPU NVIDIA. Aucun encodeur vidéo logiciel ne sera utilisé."
            }) { StatusCode = StatusCodes.Status503ServiceUnavailable };
            return;
        }

        request.Apply(profile, downmix);
        logger.LogInformation(
            "TranscodeFallback: retry={Retry} userId={UserId} itemId={ItemId} video={Codec} audio=aac stereo={Stereo}; stream copy disabled",
            finalRetry ? 2 : 1, userId, itemId, codec, downmix);
    }

    private static string? Claim(ClaimsPrincipal user, string type) => user.Claims
        .FirstOrDefault(c => string.Equals(c.Type, type, StringComparison.OrdinalIgnoreCase))?.Value;

    // Existing installations may have saved only the former name. Keep the
    // equivalence specific to the client claim, never to users or device IDs.
    private static bool MatchesClient(string[] allowed, string? actual)
    {
        static bool IsAndroidTv(string? name) =>
            string.Equals(name, PluginConfiguration.LegacyAndroidTv, StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, PluginConfiguration.AndroidTv, StringComparison.OrdinalIgnoreCase);

        return Matches(allowed, actual) || (IsAndroidTv(actual) && allowed.Any(IsAndroidTv));
    }

    private static bool Matches(string[]? values, string? actual) =>
        values is not null && (values.Length == 0 || (actual is not null && values.Contains(actual, StringComparer.OrdinalIgnoreCase)));
}
