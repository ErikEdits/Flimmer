using Jellyfin.Plugin.Flimmer.Services;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.Flimmer;

/// <summary>Registers the plugin's services.</summary>
public class ServiceRegistrator : IPluginServiceRegistrator
{
    /// <inheritdoc />
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<FlimmerStore>();
        serviceCollection.AddSingleton<TmdbService>();
        serviceCollection.AddSingleton<ChatService>();
        serviceCollection.AddSingleton<TrailerDownloads>();
        serviceCollection.AddHostedService<TrailerLibraryWatcher>();
    }
}
