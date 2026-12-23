using System.Globalization;
using System.Text.Json;
using Jellyfin.Plugin.MetadataFetcher.Configuration;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MetadataFetcher.Sources;

/// <summary>Artwork from fanart.tv: banners, logos, thumbs, clear art, backdrops and posters.</summary>
public class FanartSource(ApiClient api, Func<PluginConfiguration> configuration, ILogger<FanartSource> logger)
{
    // High definition logo and art lists come before the older small ones.
    private static readonly (string Key, ImageType Type)[] Sections =
    [
        ("movieposter", ImageType.Primary),
        ("moviebackground", ImageType.Backdrop),
        ("moviebanner", ImageType.Banner),
        ("hdmovielogo", ImageType.Logo),
        ("movielogo", ImageType.Logo),
        ("moviethumb", ImageType.Thumb),
        ("hdmovieclearart", ImageType.Art),
        ("movieart", ImageType.Art)
    ];

    /// <summary>Looks a film up by TMDb or IMDb id. Returns nothing without a key, an id or artwork.</summary>
    public async Task<IReadOnlyList<RemoteImageInfo>> GetImagesAsync(string? tmdbId, string? imdbId, string? language, CancellationToken cancellationToken)
    {
        var key = configuration().FanartApiKey.Trim();
        var id = tmdbId ?? imdbId;
        if (key.Length == 0 || id is null)
        {
            return [];
        }

        JsonElement json;
        try
        {
            json = await api.GetJsonAsync(
                "https://webservice.fanart.tv/v3/movies/" + Uri.EscapeDataString(id) + "?api_key=" + Uri.EscapeDataString(key),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException)
        {
            // fanart.tv answers 404 for films it has no artwork for. The URL holds the key, so it is not logged.
            logger.LogDebug("fanart.tv lookup failed for {Id}: {Status}", id, (ex as HttpRequestException)?.StatusCode);
            return [];
        }

        var wanted = language?.Split('-')[0];
        var images = new List<RemoteImageInfo>();
        foreach (var (section, type) in Sections)
        {
            images.AddRange(json.Items(section)
                .Select(item => (Url: item.Str("url"), Language: item.Str("lang"), Likes: int.TryParse(item.Str("likes"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var likes) ? likes : 0))
                .Where(x => x.Url is not null)
                .OrderBy(x => Rank(x.Language, wanted, type))
                .ThenByDescending(x => x.Likes)
                .Select(x => new RemoteImageInfo
                {
                    ProviderName = Plugin.PluginName,
                    Type = type,
                    Url = x.Url!.Replace("http://", "https://", StringComparison.Ordinal),
                    Language = x.Language is null or "00" ? null : x.Language,
                    CommunityRating = x.Likes,
                    RatingType = RatingType.Likes
                }));
        }

        return images;
    }

    // "00" marks artwork without text, which is best for backgrounds and worst for logos and banners.
    private static int Rank(string? language, string? wanted, ImageType type)
    {
        var textless = language is null or "00";
        if (textless && type == ImageType.Backdrop)
        {
            return 0;
        }

        return language == wanted && !textless ? 1 : language == "en" ? 2 : textless ? 3 : 4;
    }
}
