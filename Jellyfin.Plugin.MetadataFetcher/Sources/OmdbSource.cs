using System.Globalization;
using System.Text.Json;
using Jellyfin.Plugin.MetadataFetcher.Configuration;
using Jellyfin.Plugin.MetadataFetcher.Matching;
using Jellyfin.Plugin.MetadataFetcher.Parsing;

namespace Jellyfin.Plugin.MetadataFetcher.Sources;

/// <summary>OMDb (IMDb data).</summary>
public class OmdbSource(IHttpClientFactory httpClientFactory, Func<PluginConfiguration> configuration) : IMovieSource
{
    public string Name => "omdb";

    public bool IsEnabled => !string.IsNullOrWhiteSpace(configuration().OmdbApiKey);

    public async Task<IReadOnlyList<Candidate>> SearchAsync(TitleQuery query, string? language, CancellationToken cancellationToken)
    {
        var found = new Dictionary<string, Candidate>();
        foreach (var title in query.Titles.Take(3))
        {
            var path = "type=movie&s=" + Uri.EscapeDataString(title);
            var json = await GetAsync(query.Year is int y ? path + "&y=" + y.ToString(CultureInfo.InvariantCulture) : path, cancellationToken).ConfigureAwait(false);
            if (!json.Items("Search").Any() && query.Year is not null)
            {
                json = await GetAsync(path, cancellationToken).ConfigureAwait(false);
            }

            foreach (var candidate in json.Items("Search").Select(ToCandidate).OfType<Candidate>())
            {
                found.TryAdd(candidate.Id, candidate);
            }

            if (MatchScorer.PickBest(query, found.Values) is not null)
            {
                break;
            }
        }

        return found.Values.ToList();
    }

    public async Task<MovieDetails?> GetDetailsAsync(string id, string? language, CancellationToken cancellationToken)
    {
        var movie = await GetAsync("plot=full&i=" + Uri.EscapeDataString(id), cancellationToken).ConfigureAwait(false);
        var candidate = ToCandidate(movie);
        if (candidate is null)
        {
            return null;
        }

        var credits = List(movie, "Director").Select(n => new Credit(n, CreditKind.Director))
            .Concat(List(movie, "Writer").Select(n => new Credit(n, CreditKind.Writer)))
            .Concat(List(movie, "Actors").Select(n => new Credit(n, CreditKind.Actor)))
            .ToList();
        var minutes = movie.Str("Runtime")?.Split(' ')[0];

        return new MovieDetails(candidate)
        {
            PremiereDate = DateTime.TryParse(movie.Str("Released"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var date) ? date : null,
            Rating = double.TryParse(movie.Str("imdbRating"), NumberStyles.Float, CultureInfo.InvariantCulture, out var rating) ? rating : null,
            Runtime = int.TryParse(minutes, out var m) && m > 0 ? TimeSpan.FromMinutes(m) : null,
            Genres = List(movie, "Genre"),
            Studios = List(movie, "Production"),
            Countries = List(movie, "Country"),
            Credits = credits
        };
    }

    private static string[] List(JsonElement movie, string name) =>
        movie.Str(name)?.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) ?? [];

    private static Candidate? ToCandidate(JsonElement movie)
    {
        var id = movie.Str("imdbID");
        var title = movie.Str("Title");
        if (id is null || title is null)
        {
            return null;
        }

        var year = movie.Str("Year");
        return new Candidate("omdb", id, title)
        {
            Year = year?.Length >= 4 && int.TryParse(year[..4], out var y) ? y : null,
            Overview = movie.Str("Plot"),
            PosterUrl = movie.Str("Poster"),
            ImdbId = id
        };
    }

    private Task<JsonElement> GetAsync(string query, CancellationToken cancellationToken) =>
        httpClientFactory.GetJsonAsync(
            "https://www.omdbapi.com/?apikey=" + Uri.EscapeDataString(configuration().OmdbApiKey.Trim()) + "&" + query,
            cancellationToken);
}
