using Jellyfin.Data.Enums;
using Jellyfin.Plugin.MetadataFetcher.Matching;
using Jellyfin.Plugin.MetadataFetcher.Sources;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;

namespace Jellyfin.Plugin.MetadataFetcher.Providers;

/// <summary>Fallback movie metadata provider.</summary>
public class MovieProvider(MovieFinder finder, IHttpClientFactory httpClientFactory)
    : IRemoteMetadataProvider<Movie, MovieInfo>, IHasOrder
{
    public string Name => Plugin.PluginName;

    // After the built-in providers.
    public int Order => 100;

    public async Task<MetadataResult<Movie>> GetMetadata(MovieInfo info, CancellationToken cancellationToken)
    {
        var details = await finder.FindAsync(info, cancellationToken).ConfigureAwait(false);
        var result = new MetadataResult<Movie> { Provider = Name };
        if (details is null)
        {
            return result;
        }

        var match = details.Match;
        var movie = new Movie
        {
            Name = match.Title,
            OriginalTitle = match.OriginalTitle,
            Overview = match.Overview,
            ProductionYear = details.PremiereDate?.Year ?? match.Year,
            PremiereDate = details.PremiereDate,
            Tagline = details.Tagline,
            CommunityRating = (float?)details.Rating,
            RunTimeTicks = details.Runtime?.Ticks,
            Genres = details.Genres.ToArray(),
            Studios = details.Studios.ToArray(),
            ProductionLocations = details.Countries.ToArray()
        };
        SetIds(movie, match);

        foreach (var credit in details.Credits)
        {
            result.AddPerson(new PersonInfo
            {
                Name = credit.Name,
                Role = credit.Role ?? string.Empty,
                ImageUrl = credit.ImageUrl,
                Type = credit.Kind switch
                {
                    CreditKind.Director => PersonKind.Director,
                    CreditKind.Writer => PersonKind.Writer,
                    CreditKind.Producer => PersonKind.Producer,
                    _ => PersonKind.Actor
                }
            });
        }

        result.Item = movie;
        result.HasMetadata = true;
        result.QueriedById = info.ProviderIds.Count > 0;
        return result;
    }

    public async Task<IEnumerable<RemoteSearchResult>> GetSearchResults(MovieInfo searchInfo, CancellationToken cancellationToken)
    {
        var hits = await finder.SearchAsync(searchInfo, cancellationToken).ConfigureAwait(false);
        return hits.Select(hit =>
        {
            var result = new RemoteSearchResult
            {
                Name = hit.Title,
                ProductionYear = hit.Year,
                Overview = hit.Overview,
                ImageUrl = hit.PosterUrl,
                SearchProviderName = Name
            };
            SetIds(result, hit);
            return result;
        });
    }

    public Task<HttpResponseMessage> GetImageResponse(string url, CancellationToken cancellationToken) =>
        ImageRequest.GetAsync(httpClientFactory, url, cancellationToken);

    private static void SetIds(IHasProviderIds item, Candidate match)
    {
        item.SetProviderId(Plugin.ProviderKey, match.Key);
        if (match.ImdbId is not null)
        {
            item.SetProviderId(MetadataProvider.Imdb, match.ImdbId);
        }

        if (match.TmdbId is not null)
        {
            item.SetProviderId(MetadataProvider.Tmdb, match.TmdbId);
        }
    }
}

internal static class ImageRequest
{
    public static Task<HttpResponseMessage> GetAsync(IHttpClientFactory factory, string url, CancellationToken cancellationToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("User-Agent", Http.UserAgent);
        return factory.CreateClient(NamedClient.Default).SendAsync(request, cancellationToken);
    }
}
