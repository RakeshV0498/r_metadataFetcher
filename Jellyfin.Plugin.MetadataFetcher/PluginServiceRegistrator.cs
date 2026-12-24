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

        serviceCollection.AddSingleton<IServerTmdb, ServerTmdb>();
        serviceCollection.AddSingleton<FanartSource>();

        // Registration order is the order in which sources are tried.
        serviceCollection.AddSingleton<IMovieSource, ServerTmdbSource>();
        serviceCollection.AddSingleton<IMovieSource, TmdbSource>();
        serviceCollection.AddSingleton<IMovieSource, OmdbSource>();
        serviceCollection.AddSingleton<WikidataSource>();
        serviceCollection.AddSingleton<IMovieSource>(provider => provider.GetRequiredService<WikidataSource>());
        serviceCollection.AddSingleton<ILanguageLookup>(provider => provider.GetRequiredService<WikidataSource>());
        serviceCollection.AddSingleton<MovieFinder>();
    }
}
