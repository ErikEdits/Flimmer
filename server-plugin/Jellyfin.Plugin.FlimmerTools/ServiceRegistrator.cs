using Jellyfin.Plugin.FlimmerTools.Services;
using Microsoft.AspNetCore.Hosting;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.FlimmerTools;

/// <summary>Registers the plugin's services.</summary>
public class ServiceRegistrator : IPluginServiceRegistrator
{
    /// <inheritdoc />
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<ToolScanner>();
        serviceCollection.AddSingleton<RunManager>();
        serviceCollection.AddSingleton<WebProxy>();
        serviceCollection.AddTransient<IStartupFilter, WebSocketStartupFilter>();
    }
}
