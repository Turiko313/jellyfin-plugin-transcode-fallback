using Jellyfin.Plugin.TranscodeFallback.Filters;
using Jellyfin.Plugin.TranscodeFallback.Gpu;
using MediaBrowser.Controller;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Plugins;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.TranscodeFallback;

public sealed class PluginServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<IFallbackConfiguration, FallbackConfiguration>();
        serviceCollection.AddSingleton<NvencAvailability>();
        serviceCollection.AddSingleton<INvencAvailability>(sp => sp.GetRequiredService<NvencAvailability>());
        serviceCollection.AddHostedService<NvencProbeService>();

        // Preserve Jellyfin's singleton and lifecycle through a keyed inner service.
        var core = serviceCollection.Last(d => d.ServiceType == typeof(ITranscodeManager) && !d.IsKeyedService);
        serviceCollection.Remove(core);
        serviceCollection.AddKeyedSingleton<ITranscodeManager>("TranscodeFallback.Core", (sp, _) =>
            (ITranscodeManager)(core.ImplementationInstance
                ?? core.ImplementationFactory?.Invoke(sp)
                ?? ActivatorUtilities.CreateInstance(sp, core.ImplementationType!)));
        serviceCollection.AddSingleton<AdaptivePresetManager>(sp => new(
            sp.GetRequiredKeyedService<ITranscodeManager>("TranscodeFallback.Core"),
            sp.GetRequiredService<IFallbackConfiguration>(), TimeProvider.System,
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<AdaptivePresetManager>>()));
        serviceCollection.AddHostedService<PresetMonitorService>();
        serviceCollection.AddSingleton<ITranscodeManager>(sp => new GpuOnlyTranscodeManager(
            sp.GetRequiredKeyedService<ITranscodeManager>("TranscodeFallback.Core"),
            sp.GetRequiredService<IFallbackConfiguration>(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<GpuOnlyTranscodeManager>>(),
            sp.GetRequiredService<AdaptivePresetManager>()));
        serviceCollection.AddScoped<IPlaybackScope, PlaybackScope>();
        serviceCollection.AddScoped<PlaybackFallbackFilter>();
        serviceCollection.PostConfigure<MvcOptions>(options => options.Filters.Add<PlaybackFallbackFilter>());
    }
}
