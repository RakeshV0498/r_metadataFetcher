using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.MetadataFetcher.Sources;
using MediaBrowser.Common.Net;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.AnimeFetcher.Sources;

public sealed record EpisodeDetails(
    string? Title,
    string? Overview,
    string? Image,
    DateTime? AirDate,
    int? Minutes,
    float? Rating);

/// <summary>
/// Episode titles, plots and thumbnails from ani.zip, a free community service that looks them up by
/// AniList id. AniList itself has no episode plots.
/// </summary>
public partial class EpisodeGuide(IHttpClientFactory httpClientFactory, Func<PluginConfiguration> configuration, ILogger<EpisodeGuide> logger)
{
    private readonly ConcurrentDictionary<int, (DateTime Expires, JsonElement Value)> _cache = new();

    /// <summary>Gets one episode, numbered within its AniList entry. Null when unknown.</summary>
    public async Task<EpisodeDetails?> GetAsync(int aniListId, int episode, CancellationToken cancellationToken)
    {
        var data = await LoadAsync(aniListId, cancellationToken).ConfigureAwait(false);
        if (data.Get("episodes")?.Get(episode.ToString(CultureInfo.InvariantCulture)) is not JsonElement found)
        {
            return null;
        }

        var titles = found.Get("title");
        var preferred = configuration().TitleLanguage switch
        {
            "Native" => "ja",
            "Romaji" => "x-jat",
            _ => "en"
        };
        var title = titles?.ValueKind == JsonValueKind.String
            ? found.Str("title")
            : titles?.Str(preferred) ?? titles?.Str("en") ?? titles?.Str("x-jat");
        var overview = found.Str("overview") ?? found.Str("summary");

        return new EpisodeDetails(
            title?.Replace('`', '\''),
            overview is null ? null : SourceRegex().Replace(overview, string.Empty).Replace('`', '\'').Trim(),
            found.Str("image"),
            DateTime.TryParseExact(found.Str("airdate") ?? found.Str("airDate"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var date) ? date : null,
            int.TryParse(found.Str("runtime") ?? found.Str("length"), out var minutes) && minutes > 0 ? minutes : null,
            float.TryParse(found.Str("rating"), NumberStyles.Float, CultureInfo.InvariantCulture, out var rating) && rating > 0 ? rating : null);
    }

    private async Task<JsonElement> LoadAsync(int id, CancellationToken cancellationToken)
    {
        if (_cache.TryGetValue(id, out var cached) && cached.Expires > DateTime.UtcNow)
        {
            return cached.Value;
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.ani.zip/mappings?anilist_id=" + id.ToString(CultureInfo.InvariantCulture));
            request.Headers.TryAddWithoutValidation("User-Agent", "JellyfinAnimeFetcher/1.1 (Jellyfin anime metadata plugin)");
            using var response = await httpClientFactory.CreateClient(NamedClient.Default)
                .SendAsync(request, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
            var value = document.RootElement.Clone();
            if (_cache.Count >= 200)
            {
                _cache.Clear();
            }

            _cache[id] = (DateTime.UtcNow.AddMinutes(30), value);
            return value;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException
            || (ex is TaskCanceledException { InnerException: TimeoutException }))
        {
            logger.LogWarning("Episode details lookup failed for AniList {Id}: {Error}", id, ex.GetType().Name);
            return default;
        }
    }

    // Plots often end with a credit such as "Source: crunchyroll".
    [GeneratedRegex(@"\n\s*Source:.*$", RegexOptions.Singleline)]
    private static partial Regex SourceRegex();
}
