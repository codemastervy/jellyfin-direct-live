using Jellyfin.Plugin.HomeMediaDirectLive.Channels;
using Jellyfin.Plugin.HomeMediaDirectLive.Injection;
using Jellyfin.Plugin.HomeMediaDirectLive.Stats;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.HomeMediaDirectLive;

/// <summary>Registers the plugin's services.</summary>
public class ServiceRegistrator : IPluginServiceRegistrator
{
    /// <inheritdoc />
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddHttpContextAccessor();
        serviceCollection.AddSingleton<PlaylistService>();
        serviceCollection.AddSingleton(sp => new StatsStore(
            Path.Combine(sp.GetRequiredService<IApplicationPaths>().PluginConfigurationsPath, "HomeMediaDirectLive", "stats.json")));
        serviceCollection.AddSingleton<IMediaSourceProvider, DirectSourceProvider>();
        serviceCollection.AddHostedService<WebInjector>();
        serviceCollection.AddHostedService<PlaybackListener>();
    }
}
