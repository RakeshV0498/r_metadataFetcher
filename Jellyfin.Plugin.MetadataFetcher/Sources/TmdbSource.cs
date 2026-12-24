using System.Globalization;
using System.Text.Json;
using Jellyfin.Plugin.MetadataFetcher.Configuration;
using Jellyfin.Plugin.MetadataFetcher.Matching;
using Jellyfin.Plugin.MetadataFetcher.Parsing;

namespace Jellyfin.Plugin.MetadataFetcher.Sources;

/// <summary>TMDb, searched with every title variant and checked against alternative titles.</summary>
public class TmdbSource(ApiClient api, Func<PluginConfiguration> configuration) : IMovieSource
{
    private const string Api = "https://api.themoviedb.org/3/";
    private const string Images = "https://image.tmdb.org/t/p/";

    public string Name => "tmdb";

    public bool IsEnabled => !string.IsNullOrWhiteSpace(configuration().TmdbApiKey);

    public async Task<IReadOnlyList<Candidate>> SearchAsync(TitleQuery query, string? language, CancellationToken cancellationToken)
    {
        var found = new Dictionary<string, Candidate>();
        foreach (var title in query.Titles.Take(3))
        {
            var path = "search/movie?include_adult=false&query=" + Uri.EscapeDataString(title) + Language(language);
            var results = await SearchPageAsync(query.Year is int y ? path + "&year=" + y.ToString(CultureInfo.InvariantCulture) : path, cancellationToken).ConfigureAwait(false);
            if (results.Count == 0 && query.Year is not null)
            {
                results = await SearchPageAsync(path, cancellationToken).ConfigureAwait(false);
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

        foreach (var title in query.RespelledTitles().Concat(query.ShortenedTitles()))
        {
            var path = "search/movie?include_adult=false&query=" + Uri.EscapeDataString(title) + Language(language)
                + "&year=" + query.Year?.ToString(CultureInfo.InvariantCulture);
            foreach (var candidate in await SearchPageAsync(path, cancellationToken).ConfigureAwait(false))
            {
                found.TryAdd(candidate.Id, candidate);
            }

            if (MatchScorer.PickBest(query, found.Values) is not null)
            {
                return found.Values.ToList();
            }
        }

        // TMDb also matches on alternative titles but does not return them, so fetch them for the top hits.
        foreach (var candidate in found.Values.Take(3).ToList())
        {
            var json = await GetAsync($"movie/{candidate.Id}/alternative_titles", cancellationToken).ConfigureAwait(false);
            found[candidate.Id] = candidate with
            {
                AlternateTitles = json.Items("titles").Select(t => t.Str("title")).OfType<string>().ToList()
            };
        }

        return found.Values.ToList();
    }

    public async Task<MovieDetails?> GetDetailsAsync(string id, string? language, CancellationToken cancellationToken)
    {
        if (id.StartsWith("tt", StringComparison.Ordinal))
        {
            var find = await GetAsync($"find/{Uri.EscapeDataString(id)}?external_source=imdb_id", cancellationToken).ConfigureAwait(false);
            var hit = find.Items("movie_results").Select(m => m.Str("id")).FirstOrDefault();
            if (hit is null)
            {
                return null;
            }

            id = hit;
        }

        var movie = await GetAsync(
            $"movie/{Uri.EscapeDataString(id)}?append_to_response=credits{Language(language)}",
            cancellationToken).ConfigureAwait(false);
        var candidate = ToCandidate(movie);
        if (candidate is null)
        {
            return null;
        }

        var credits = new List<Credit>();
        if (movie.Get("credits") is JsonElement people)
        {
            credits.AddRange(people.Items("cast").Take(20).Select(p => Person(p, CreditKind.Actor, p.Str("character"))).OfType<Credit>());
            foreach (var member in people.Items("crew"))
            {
                CreditKind? kind = member.Str("job") switch
                {
                    "Director" => CreditKind.Director,
                    "Screenplay" or "Writer" => CreditKind.Writer,
                    "Producer" => CreditKind.Producer,
                    _ => null
                };
                if (kind is not null && Person(member, kind.Value, null) is Credit credit)
                {
                    credits.Add(credit);
                }
            }
        }

        var rating = Number(movie.Str("vote_average"));
        var minutes = Number(movie.Str("runtime"));
        var backdrop = movie.Str("backdrop_path");
        return new MovieDetails(candidate)
        {
            PremiereDate = Date(movie.Str("release_date")),
            Tagline = movie.Str("tagline"),
            Rating = rating > 0 ? rating : null,
            Runtime = minutes > 0 ? TimeSpan.FromMinutes(minutes.Value) : null,
            Genres = Names(movie, "genres"),
            Studios = Names(movie, "production_companies"),
            Countries = Names(movie, "production_countries"),
            Credits = credits,
            BackdropUrl = backdrop is null ? null : Images + "original" + backdrop
        };
    }

    private static Candidate? ToCandidate(JsonElement movie)
    {
        var id = movie.Str("id");
        var title = movie.Str("title");
        if (id is null || title is null)
        {
            return null;
        }

        var poster = movie.Str("poster_path");
        return new Candidate("tmdb", id, title)
        {
            OriginalTitle = movie.Str("original_title"),
            Language = movie.Str("original_language"),
            Year = Date(movie.Str("release_date"))?.Year,
            Overview = movie.Str("overview"),
            PosterUrl = poster is null ? null : Images + "original" + poster,
            ImdbId = movie.Str("imdb_id"),
            TmdbId = id
        };
    }

    private static Credit? Person(JsonElement person, CreditKind kind, string? role)
    {
        var name = person.Str("name");
        var profile = person.Str("profile_path");
        return name is null ? null : new Credit(name, kind, role, profile is null ? null : Images + "w300" + profile);
    }

    private static List<string> Names(JsonElement movie, string property) =>
        movie.Items(property).Select(x => x.Str("name")).OfType<string>().ToList();

    private static double? Number(string? value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : null;

    private static DateTime? Date(string? value) =>
        DateTime.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var date)
            ? date
            : null;

    private static string Language(string? language) =>
        string.IsNullOrWhiteSpace(language) ? string.Empty : "&language=" + Uri.EscapeDataString(language);

    private async Task<List<Candidate>> SearchPageAsync(string path, CancellationToken cancellationToken)
    {
        var json = await GetAsync(path, cancellationToken).ConfigureAwait(false);
        return json.Items("results").Take(10).Select(ToCandidate).OfType<Candidate>().ToList();
    }

    private Task<JsonElement> GetAsync(string path, CancellationToken cancellationToken)
    {
        // v4 read access tokens are JWTs and go in a header; v3 keys go in the query.
        var key = configuration().TmdbApiKey.Trim();
        if (key.StartsWith("eyJ", StringComparison.Ordinal))
        {
            return api.GetJsonAsync(Api + path, cancellationToken, key);
        }

        var separator = path.Contains('?', StringComparison.Ordinal) ? "&" : "?";
        return api.GetJsonAsync(Api + path + separator + "api_key=" + Uri.EscapeDataString(key), cancellationToken);
    }
}
