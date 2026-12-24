using System.Globalization;
using System.Text.Json;
using Jellyfin.Plugin.AnimeFetcher.Matching;
using Jellyfin.Plugin.AnimeFetcher.Parsing;
using Jellyfin.Plugin.AnimeFetcher.Sources;
using Jellyfin.Plugin.MetadataFetcher.Matching;
using Jellyfin.Plugin.MetadataFetcher.Parsing;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.AnimeFetcher;

/// <summary>Finds anime on AniList.</summary>
public class AnimeFinder(AniListClient client, Func<PluginConfiguration> configuration, ILogger<AnimeFinder> logger)
{
    private const int LongestChain = 20;

    public static TitleQuery BuildQuery(string? name, string? path, int? year)
    {
        var fromName = AnimeNameParser.Parse(name).Query;
        var fromPath = AnimeNameParser.Parse(Path.GetFileName(path)).Query;
        return new TitleQuery(
            fromName.Titles.Concat(fromPath.Titles).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            year ?? fromName.Year ?? fromPath.Year);
    }

    public Task<Anime?> GetAsync(string? id, CancellationToken cancellationToken) =>
        int.TryParse(id, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)
            ? TryAsync(async () => await LoadAsync(number, cancellationToken).ConfigureAwait(false))
            : Task.FromResult<Anime?>(null);

    /// <summary>The entry that is safe to apply automatically, or null.</summary>
    public async Task<Anime?> FindAsync(TitleQuery query, bool film, CancellationToken cancellationToken)
    {
        var hits = await SearchAsync(query, film, true, cancellationToken).ConfigureAwait(false);
        var language = configuration().TitleLanguage;
        // Promotional shorts often carry a film's title, so films are considered on their own first.
        var best = (film ? MatchScorer.PickBest(query, hits.Where(h => h.Format == "MOVIE").Select(h => h.ToCandidate(language))) : null)
            ?? MatchScorer.PickBest(query, hits.Select(h => h.ToCandidate(language)));
        if (best is null)
        {
            logger.LogInformation("No confident AniList match for {Titles} ({Year})", string.Join(" / ", query.Titles.Take(3)), query.Year);
            return null;
        }

        var match = hits.First(h => h.Id.ToString(CultureInfo.InvariantCulture) == best.Id);
        logger.LogInformation("Matched {Title} to AniList {Id}", query.Titles[0], match.Id);
        return match;
    }

    /// <summary>Hits best first. Series libraries get series formats, film libraries the rest.</summary>
    public async Task<IReadOnlyList<Anime>> SearchAsync(TitleQuery query, bool film, bool stopWhenFound, CancellationToken cancellationToken)
    {
        var found = new Dictionary<int, Anime>();
        var language = configuration().TitleLanguage;
        foreach (var title in query.Titles.Take(3))
        {
            var results = await TryAsync(async () => await client.SearchAsync(title, cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
            foreach (var anime in (results ?? []).Select(Anime.From).OfType<Anime>().Where(a => film ? a.Format != "TV" : a.IsSeries))
            {
                found.TryAdd(anime.Id, anime);
            }

            if (stopWhenFound && MatchScorer.PickBest(query, found.Values.Select(a => a.ToCandidate(language))) is not null)
            {
                break;
            }
        }

        return found.Values.OrderByDescending(a => MatchScorer.Score(query, a.ToCandidate(language))).ToList();
    }

    /// <summary>The first season of the show an entry belongs to.</summary>
    public async Task<Anime> FirstSeasonAsync(Anime anime, CancellationToken cancellationToken)
    {
        var first = anime;
        var current = anime;
        for (var i = 0; i < LongestChain && current.Prequel is int id; i++)
        {
            var previous = await GetAsync(id.ToString(CultureInfo.InvariantCulture), cancellationToken).ConfigureAwait(false);
            if (previous is null)
            {
                break;
            }

            current = previous;
            first = previous.IsSeries ? previous : first;
        }

        return first;
    }

    /// <summary>The seasons of a show, from its first entry onwards.</summary>
    public async Task<IReadOnlyList<IReadOnlyList<Anime>>> SeasonsAsync(Anime first, CancellationToken cancellationToken)
    {
        var chain = new List<Anime> { first };
        var seen = new HashSet<int> { first.Id };

        // Films and OVAs can sit between two seasons, so they are walked through and filtered later.
        while (chain.Count < LongestChain && chain[^1].Sequel is int id && seen.Add(id))
        {
            var next = await GetAsync(id.ToString(CultureInfo.InvariantCulture), cancellationToken).ConfigureAwait(false);
            if (next is null)
            {
                break;
            }

            chain.Add(next);
        }

        return SeasonMap.Build(chain);
    }

    /// <summary>
    /// The seasons of the show with this id. The id may belong to a later season, as when another
    /// plugin saved it, so the chain is followed back to the start first.
    /// </summary>
    public async Task<IReadOnlyList<IReadOnlyList<Anime>>?> ShowAsync(string? seriesId, CancellationToken cancellationToken)
    {
        var anime = await GetAsync(seriesId, cancellationToken).ConfigureAwait(false);
        if (anime is null)
        {
            return null;
        }

        var first = await FirstSeasonAsync(anime, cancellationToken).ConfigureAwait(false);
        return await SeasonsAsync(first, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Places an episode file in its show. The numbers are read from the file each time.</summary>
    public async Task<EpisodeSlot?> LocateAsync(string? seriesId, string? path, int? indexNumber, CancellationToken cancellationToken)
    {
        var file = AnimeNameParser.Parse(Path.GetFileName(path));
        var folder = AnimeNameParser.Parse(Path.GetFileName(Path.GetDirectoryName(path)));
        if ((file.Episode ?? indexNumber) is not int episode
            || await ShowAsync(seriesId, cancellationToken).ConfigureAwait(false) is not { } seasons)
        {
            return null;
        }

        var slot = SeasonMap.Resolve(seasons, file.Season ?? folder.Season, episode);

        // "Season 2/Show - 30" may count from the first episode of the show rather than of the season.
        return slot is null && file.Season is null ? SeasonMap.Resolve(seasons, null, episode) : slot;
    }

    private async Task<Anime?> LoadAsync(int id, CancellationToken cancellationToken) =>
        await client.GetAsync(id, cancellationToken).ConfigureAwait(false) is JsonElement media ? Anime.From(media) : null;

    private async Task<T?> TryAsync<T>(Func<Task<T?>> action)
        where T : class
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException
            || (ex is TaskCanceledException { InnerException: TimeoutException }))
        {
            logger.LogWarning("AniList request failed: {Error} {Status}", ex.GetType().Name, (ex as HttpRequestException)?.StatusCode);
            return null;
        }
    }
}
