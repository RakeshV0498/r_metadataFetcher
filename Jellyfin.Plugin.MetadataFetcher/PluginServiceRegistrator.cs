using Jellyfin.Plugin.MetadataFetcher.Configuration;
using Jellyfin.Plugin.MetadataFetcher.Matching;
using Jellyfin.Plugin.MetadataFetcher.Sources;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.MetadataFetcher;

/// <summary>Registers the plugin's services.</summary>
public class PluginServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<Func<PluginConfiguration>>(
            () => Plugin.Instance?.Configuration ?? new PluginConfiguration());

        serviceCollection.AddSingleton<ApiClient>();

        // Registration order is the order in which sources are tried.
        serviceCollection.AddSingleton<IMovieSource, TmdbSource>();
        serviceCollection.AddSingleton<IMovieSource, OmdbSource>();
        serviceCollection.AddSingleton<IMovieSource, WikidataSource>();
        serviceCollection.AddSingleton<MovieFinder>();
    }
}
