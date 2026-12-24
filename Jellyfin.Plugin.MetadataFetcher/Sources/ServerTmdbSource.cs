using System.Globalization;
using Jellyfin.Plugin.MetadataFetcher.Configuration;
using Jellyfin.Plugin.MetadataFetcher.Matching;
using Jellyfin.Plugin.MetadataFetcher.Parsing;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;

namespace Jellyfin.Plugin.MetadataFetcher.Sources;

/// <summary>Search through the TMDb plugin that ships with Jellyfin.</summary>
public interface IServerTmdb
{
    Task<IEnumerable<RemoteSearchResult>> SearchAsync(MovieInfo info, CancellationToken cancellationToken);
}

public class ServerTmdb(IProviderManager providerManager) : IServerTmdb
{
    public Task<IEnumerable<RemoteSearchResult>> SearchAsync(MovieInfo info, CancellationToken cancellationToken) =>
        providerManager.GetRemoteSearchResults<Movie, MovieInfo>(
            new RemoteSearchQuery<MovieInfo>
            {
                SearchInfo = info,
                SearchProviderName = "TheMovieDb",
                IncludeDisabledProviders = true
            },
            cancellationToken);
}

/// <summary>
/// Identifies films against the server's TMDb plugin, so titles and ids agree with it and it can
/// supply the details. Needs no API key.
/// </summary>
public class ServerTmdbSource(IServerTmdb tmdb, Func<PluginConfiguration> configuration, ILanguageLookup? languages = null) : IMovieSource
{
    public const string SourceName = "server-tmdb";

    public string Name => SourceName;

    public bool IsEnabled => configuration().UseServerTmdb;

    public async Task<IReadOnlyList<Candidate>> SearchAsync(TitleQuery query, string? language, CancellationToken cancellationToken)
    {
        var found = new Dictionary<string, Candidate>();
        foreach (var title in query.Titles.Take(3))
        {
            var results = await QueryAsync(new MovieInfo { Name = title, Year = query.Year, MetadataLanguage = language }, cancellationToken).ConfigureAwait(false);

            // The year in a file name can be wrong, so look without it when nothing fits.
            if (query.Year is not null && MatchScorer.PickBest(query, results) is null)
            {
                var anyYear = await QueryAsync(new MovieInfo { Name = title, MetadataLanguage = language }, cancellationToken).ConfigureAwait(false);
                results = results.Concat(anyYear).DistinctBy(c => c.Id).ToList();
            }

            if (title == query.Titles[0])
            {
                results = TrustSoleHit(title, query.Year, results);
            }

            foreach (var candidate in results)
            {
                found.TryAdd(candidate.Id, candidate);
            }

            if (MatchScorer.PickBest(query, found.Values) is not null)
            {
                return found.Values.ToList();
            }
        }

        await AddLanguagesAsync(query, found, language, cancellationToken).ConfigureAwait(false);
        if (MatchScorer.PickBest(query, found.Values) is not null)
        {
            return found.Values.ToList();
        }

        foreach (var title in query.RespelledTitles().Concat(query.ShortenedTitles()))
        {
            foreach (var candidate in await QueryAsync(new MovieInfo { Name = title, Year = query.Year, MetadataLanguage = language }, cancellationToken).ConfigureAwait(false))
            {
                found.TryAdd(candidate.Id, candidate);
            }

            await AddLanguagesAsync(query, found, language, cancellationToken).ConfigureAwait(false);
            if (MatchScorer.PickBest(query, found.Values) is not null)
            {
                break;
            }
        }

        return found.Values.ToList();
    }

    public async Task<MovieDetails?> GetDetailsAsync(string id, string? language, CancellationToken cancellationToken)
    {
        var info = new MovieInfo { MetadataLanguage = language };
        var byImdb = id.StartsWith("tt", StringComparison.Ordinal);
        info.SetProviderId(byImdb ? MetadataProvider.Imdb : MetadataProvider.Tmdb, id);

        var hit = (await tmdb.SearchAsync(info, cancellationToken).ConfigureAwait(false)).FirstOrDefault();
        if (hit is null || ToCandidate(hit) is not Candidate candidate)
        {
            return null;
        }

        if (byImdb)
        {
            candidate = candidate with { ImdbId = id };
        }

        return new MovieDetails(candidate) { PremiereDate = hit.PremiereDate };
    }

    // TMDb matches alternative titles but returns only the main one ("Surya's Saturday" is listed as
    // "Saripodhaa Sanivaaram"). When a long enough title finds exactly one film from about the right
    // year, that is taken as a match on such a title.
    private static List<Candidate> TrustSoleHit(string title, int? year, List<Candidate> results)
    {
        if (results.Count != 1 || year is null || results[0].Year is not int found)
        {
            return results;
        }

        var words = title.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        var trusted = (words >= 2 && found == year) || (words >= 3 && Math.Abs(found - year.Value) <= 2);
        return trusted ? [results[0] with { AlternateTitles = [title] }] : results;
    }

    private static Candidate? ToCandidate(RemoteSearchResult result)
    {
        var id = result.GetProviderId(MetadataProvider.Tmdb);
        if (id is null || string.IsNullOrWhiteSpace(result.Name))
        {
            return null;
        }

        return new Candidate(SourceName, id, result.Name)
        {
            Year = result.ProductionYear ?? result.PremiereDate?.Year,
            Overview = result.Overview,
            PosterUrl = result.ImageUrl,
            ImdbId = result.GetProviderId(MetadataProvider.Imdb),
            TmdbId = id.ToString(CultureInfo.InvariantCulture)
        };
    }

    // Jellyfin's search results carry no language, so it is looked up for films that tie.
    private async Task AddLanguagesAsync(TitleQuery query, Dictionary<string, Candidate> found, string? language, CancellationToken cancellationToken)
    {
        var tied = MatchScorer.Tied(query, found.Values);
        if (languages is null || query.Language is null || tied.Count < 2)
        {
            return;
        }

        foreach (var candidate in tied.Take(4).Where(c => c.Language is null))
        {
            var imdb = candidate.ImdbId
                ?? (await GetDetailsAsync(candidate.Id, language, cancellationToken).ConfigureAwait(false))?.Match.ImdbId;
            if (imdb is not null)
            {
                var spoken = await languages.LanguageOfAsync(imdb, cancellationToken).ConfigureAwait(false);
                found[candidate.Id] = candidate with { ImdbId = imdb, Language = spoken };
            }
        }
    }

    private async Task<List<Candidate>> QueryAsync(MovieInfo info, CancellationToken cancellationToken) =>
        (await tmdb.SearchAsync(info, cancellationToken).ConfigureAwait(false))
            .Take(20).Select(ToCandidate).OfType<Candidate>().ToList();
}
