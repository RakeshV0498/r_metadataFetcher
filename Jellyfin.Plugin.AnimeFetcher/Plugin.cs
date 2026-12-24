using Jellyfin.Plugin.AnimeFetcher.Sources;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.AnimeFetcher;

/// <summary>Plugin entry point.</summary>
public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    public const string PluginName = "Anime Fetcher";

    /// <summary>Key of the AniList id in an item's provider ids.</summary>
    public const string ProviderKey = "AniList";

    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
    }

    public static Plugin? Instance { get; private set; }

    public override string Name => PluginName;

    public override Guid Id => Guid.Parse("3b9a7e15-6c2d-4f81-a94e-d07b25c6f143");

    public override string Description => "Anime metadata from AniList, for messy file names and odd numbering.";

    public IEnumerable<PluginPageInfo> GetPages() =>
    [
        new PluginPageInfo { Name = Name, EmbeddedResourcePath = GetType().Namespace + ".Configuration.configPage.html" }
    ];
}

/// <summary>User settings.</summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>"English", "Romaji" or "Native".</summary>
    public string TitleLanguage { get; set; } = "English";

    /// <summary>Change season and episode numbers to match AniList (for "Show - 57" style files).</summary>
    public bool FixNumbering { get; set; } = true;
}

public class PluginServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<Func<PluginConfiguration>>(() => Plugin.Instance?.Configuration ?? new PluginConfiguration());
        serviceCollection.AddSingleton<AniListClient>();
        serviceCollection.AddSingleton<AnimeFinder>();
        serviceCollection.AddSingleton<EpisodeGuide>();
    }
}
