using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.MetadataFetcher.Configuration;

/// <summary>User settings.</summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>TMDb v3 API key or v4 read access token. Empty disables TMDb.</summary>
    public string TmdbApiKey { get; set; } = string.Empty;

    /// <summary>OMDb API key. Empty disables OMDb.</summary>
    public string OmdbApiKey { get; set; } = string.Empty;

    /// <summary>Optional email or URL sent to Wikimedia so it can reach the server's operator.</summary>
    public string ContactInfo { get; set; } = string.Empty;

    /// <summary>Personal fanart.tv API key. Empty disables fanart.tv artwork.</summary>
    public string FanartApiKey { get; set; } = string.Empty;

    /// <summary>Match films against the server's own TMDb plugin first.</summary>
    public bool UseServerTmdb { get; set; } = true;

    public bool EnableWikidata { get; set; } = true;

    /// <summary>Comma separated language codes whose Wikidata titles are matched against file names.</summary>
    public string SearchLanguages { get; set; } = "en,hi,kn,ta,te,ml";
}
