using System.Text.Json;
using Jellyfin.Plugin.MetadataFetcher.Parsing;
using Jellyfin.Plugin.MetadataFetcher.Sources;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MetadataFetcher.Matching;

/// <summary>Finds a film across the enabled sources.</summary>
public class MovieFinder(IEnumerable<IMovieSource> sources, ILogger<MovieFinder> logger)
{
    public static TitleQuery BuildQuery(ItemLookupInfo info)
    {
        var fromName = TitleCleaner.Parse(info.Name, info.Year);
        var titles = fromName.Titles.ToList();
        var year = fromName.Year;

        if (!string.IsNullOrEmpty(info.Path))
        {
            // The folder is only trusted when it carries a year, so "Movies" is never searched.
            var folder = TitleCleaner.Parse(Path.GetFileName(Path.GetDirectoryName(info.Path)), null);
            var file = TitleCleaner.Parse(Path.GetFileName(info.Path), null);
            year ??= file.Year ?? folder.Year;
            titles.AddRange(file.Titles);
            if (folder.Year is not null)
            {
                titles.AddRange(folder.Titles);
            }
        }

        var language = fromName.Language
            ?? (string.IsNullOrEmpty(info.Path) ? null : TitleCleaner.Parse(Path.GetFileName(info.Path)).Language);
        return new TitleQuery(titles.Distinct(StringComparer.OrdinalIgnoreCase).ToList(), year) { Language = language };
    }

    /// <summary>Automatic identification: by known id first, then by a confident title match.</summary>
    public async Task<MovieDetails?> FindAsync(ItemLookupInfo info, CancellationToken cancellationToken)
    {
        var language = info.MetadataLanguage;
        var enabled = sources.Where(s => s.IsEnabled).ToList();

        var byId = await FindByIdAsync(info, enabled, language, cancellationToken).ConfigureAwait(false);
        if (byId is not null)
        {
            return await LinkToServerTmdbAsync(byId, enabled, language, cancellationToken).ConfigureAwait(false);
        }

        // A known id that no source has must not be replaced by a guess from the file name.
        if (info.GetProviderId(MetadataProvider.Imdb) is not null || info.GetProviderId(MetadataProvider.Tmdb) is not null)
        {
            return null;
        }

        var query = BuildQuery(info);
        if (query.Titles.Count == 0)
        {
            return null;
        }

        foreach (var source in enabled)
        {
            logger.LogInformation("Searching {Source} for {Titles} ({Year})", source.Name, string.Join(" / ", query.Titles.Take(3)), query.Year);
            var details = await TryAsync(source, async () =>
            {
                var hits = await source.SearchAsync(query, language, cancellationToken).ConfigureAwait(false);
                var best = MatchScorer.PickBest(query, hits);
                return best is null ? null : await source.GetDetailsAsync(best.Id, language, cancellationToken).ConfigureAwait(false);
            }).ConfigureAwait(false);
            if (details is not null)
            {
                logger.LogInformation("Matched {Name} to {Title} ({Id})", info.Name, details.Match.Title, details.Match.Key);
                return await LinkToServerTmdbAsync(details, enabled, language, cancellationToken).ConfigureAwait(false);
            }
        }

        logger.LogInformation("No confident match for {Name}", info.Name);

        return null;
    }

    /// <summary>Manual "Identify": every hit, best first, so the user can choose.</summary>
    public async Task<IReadOnlyList<Candidate>> SearchAsync(ItemLookupInfo info, CancellationToken cancellationToken)
    {
        var enabled = sources.Where(s => s.IsEnabled).ToList();
        var byId = await FindByIdAsync(info, enabled, info.MetadataLanguage, cancellationToken).ConfigureAwait(false);
        if (byId is not null)
        {
            return [byId.Match];
        }

        var query = BuildQuery(info);
        var results = new List<Candidate>();
        foreach (var source in enabled)
        {
            var hits = await TryAsync<IReadOnlyList<Candidate>>(source, async () => await source.SearchAsync(query, info.MetadataLanguage, cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
            results.AddRange(hits ?? []);
        }

        return results.OrderByDescending(c => MatchScorer.Score(query, c)).Take(20).ToList();
    }

    /// <summary>
    /// Swaps a match from another source for the server's TMDb record of the same film, so that the
    /// title and ids are the ones the TMDb plugin knows. Keeps the match when TMDb has no such film.
    /// </summary>
    private async Task<MovieDetails> LinkToServerTmdbAsync(MovieDetails details, List<IMovieSource> enabled, string? language, CancellationToken cancellationToken)
    {
        var server = enabled.FirstOrDefault(s => s.Name == ServerTmdbSource.SourceName);
        var match = details.Match;
        if (server is null || match.Source == ServerTmdbSource.SourceName)
        {
            return details;
        }

        var linked = await TryAsync(server, async () =>
        {
            foreach (var id in new[] { match.TmdbId, match.ImdbId }.OfType<string>())
            {
                if (await server.GetDetailsAsync(id, language, cancellationToken).ConfigureAwait(false) is MovieDetails byId)
                {
                    return byId;
                }
            }

            // Without a shared id, only a title and year match is trusted.
            if (match.Year is null)
            {
                return null;
            }

            var titles = new[] { match.Title, match.OriginalTitle }.OfType<string>().Distinct().ToList();
            var query = new TitleQuery(titles, match.Year);
            var best = MatchScorer.PickBest(query, await server.SearchAsync(query, language, cancellationToken).ConfigureAwait(false));
            return best is null ? null : new MovieDetails(best);
        }).ConfigureAwait(false);

        if (linked is null)
        {
            return details;
        }

        return linked with { Match = linked.Match with { ImdbId = linked.Match.ImdbId ?? match.ImdbId } };
    }

    private async Task<MovieDetails?> FindByIdAsync(ItemLookupInfo info, List<IMovieSource> enabled, string? language, CancellationToken cancellationToken)
    {
        var lookups = new List<(IMovieSource Source, string Id)>();
        var own = info.GetProviderId(Plugin.ProviderKey)?.Split(':', 2);
        var tmdb = info.GetProviderId(MetadataProvider.Tmdb);
        var imdb = info.GetProviderId(MetadataProvider.Imdb);
        foreach (var source in enabled)
        {
            if (own?.Length == 2 && own[0] == source.Name)
            {
                lookups.Insert(0, (source, own[1]));
            }

            if (source.Name is "tmdb" or ServerTmdbSource.SourceName && tmdb is not null)
            {
                lookups.Add((source, tmdb));
            }

            if (imdb is not null)
            {
                lookups.Add((source, imdb));
            }
        }

        foreach (var (source, id) in lookups)
        {
            var details = await TryAsync(source, () => source.GetDetailsAsync(id, language, cancellationToken)).ConfigureAwait(false);

            // A stored id of ours is stale if the user has since set a different IMDb id.
            if (details is not null && (imdb is null || details.Match.ImdbId is null || details.Match.ImdbId == imdb))
            {
                return details;
            }
        }

        return null;
    }

    // One failing source must not stop the others.
    private async Task<T?> TryAsync<T>(IMovieSource source, Func<Task<T?>> action)
        where T : class
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException
            || (ex is TaskCanceledException { InnerException: TimeoutException }))
        {
            // Request URLs can contain API keys, so only the type and status are logged.
            logger.LogWarning("{Source} lookup failed: {Error} {Status}", source.Name, ex.GetType().Name, (ex as HttpRequestException)?.StatusCode);
            return null;
        }
    }
}
