using Jellyfin.Plugin.MetadataFetcher.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.MetadataFetcher;

/// <summary>Plugin entry point.</summary>
public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    /// <summary>Display name, also the provider name shown in library settings.</summary>
    public const string PluginName = "Metadata Fetcher";

    /// <summary>Key under which the matched source record is stored in an item's provider ids.</summary>
    public const string ProviderKey = "MetadataFetcher";

    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
    }

    public static Plugin? Instance { get; private set; }

    public override string Name => PluginName;

    public override Guid Id => Guid.Parse("7c1f4d2a-93be-4a58-b0c6-2f8d5e417a9b");

    public override string Description => "Fallback movie metadata for films other providers cannot identify.";

    public IEnumerable<PluginPageInfo> GetPages() =>
    [
        new PluginPageInfo
        {
            Name = Name,
            EmbeddedResourcePath = GetType().Namespace + ".Configuration.configPage.html"
        }
    ];
}
