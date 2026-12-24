using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.MetadataFetcher.Configuration;
using Jellyfin.Plugin.MetadataFetcher.Matching;
using Jellyfin.Plugin.MetadataFetcher.Parsing;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MetadataFetcher.Sources;

/// <summary>Facts from Wikidata, plot summary and poster from Wikipedia.</summary>
public partial class WikidataSource(ApiClient api, Func<PluginConfiguration> configuration, ILogger<WikidataSource> logger) : IMovieSource, ILanguageLookup
{
    private const string Api = "https://www.wikidata.org/w/api.php?format=json&";

    // Film, animated film, animated feature, short, documentary, television film, silent film, 3D film.
    private static readonly string[] FilmTypes =
        ["Q11424", "Q202866", "Q29168811", "Q24862", "Q93204", "Q506240", "Q226730", "Q229390"];

    private static readonly Dictionary<string, string> LanguageItems = new(StringComparer.Ordinal)
    {
        ["Q5885"] = "ta", ["Q8097"] = "te", ["Q33673"] = "kn", ["Q36236"] = "ml", ["Q1568"] = "hi",
        ["Q1860"] = "en", ["Q9610"] = "bn", ["Q1571"] = "mr", ["Q58635"] = "pa", ["Q5137"] = "gu",
        ["Q9176"] = "ko", ["Q5287"] = "ja", ["Q7850"] = "zh"
    };

    public string Name => "wikidata";

    public bool IsEnabled => configuration().EnableWikidata;

    public async Task<IReadOnlyList<Candidate>> SearchAsync(TitleQuery query, string? language, CancellationToken cancellationToken)
    {
        var filter = " haswbstatement:" + string.Join('|', FilmTypes.Select(t => "P31=" + t));
        var languages = Languages(language);
        var found = new Dictionary<string, Candidate>();
        foreach (var title in query.Titles.Take(3))
        {
            var json = await api.GetJsonAsync(
                Api + "action=query&list=search&srlimit=10&srsearch=" + Uri.EscapeDataString(title + filter),
                cancellationToken).ConfigureAwait(false);
            var ids = json.Get("query")?.Items("search").Select(r => r.Str("title")).OfType<string>()
                .Where(id => !found.ContainsKey(id)).ToList() ?? [];

            foreach (var entity in await EntitiesAsync(ids, "labels|aliases|claims|sitelinks", languages, cancellationToken).ConfigureAwait(false))
            {
                if (ToCandidate(entity, languages) is Candidate candidate)
                {
                    // An entity has several release dates; prefer the one matching the file's year.
                    var year = Dates(entity).Select(d => (int?)d.Year).FirstOrDefault(y => y == query.Year) ?? candidate.Year;
                    found.TryAdd(candidate.Id, candidate with { Year = year });
                }
            }

            if (MatchScorer.PickBest(query, found.Values) is not null)
            {
                break;
            }
        }

        return found.Values.ToList();
    }

    public async Task<string?> LanguageOfAsync(string imdbId, CancellationToken cancellationToken)
    {
        if (!IsEnabled)
        {
            return null;
        }

        var json = await api.GetJsonAsync(
            Api + "action=query&list=search&srlimit=1&srsearch=" + Uri.EscapeDataString("haswbstatement:P345=" + imdbId),
            cancellationToken).ConfigureAwait(false);
        var ids = json.Get("query")?.Items("search").Select(r => r.Str("title")).OfType<string>().ToList() ?? [];
        var entities = await EntitiesAsync(ids, "claims", ["en"], cancellationToken).ConfigureAwait(false);
        return entities.Select(LanguageOf).FirstOrDefault(code => code is not null);
    }

    // A film made in several languages has none that decides between remakes.
    private static string? LanguageOf(JsonElement entity)
    {
        var languages = EntityIds(entity, "P364").Distinct().ToList();
        return languages.Count == 1 ? LanguageItems.GetValueOrDefault(languages[0]) : null;
    }

    public async Task<MovieDetails?> GetDetailsAsync(string id, string? language, CancellationToken cancellationToken)
    {
        if (id.StartsWith("tt", StringComparison.Ordinal))
        {
            var json = await api.GetJsonAsync(
                Api + "action=query&list=search&srlimit=1&srsearch=" + Uri.EscapeDataString("haswbstatement:P345=" + id),
                cancellationToken).ConfigureAwait(false);
            var hit = json.Get("query")?.Items("search").Select(r => r.Str("title")).FirstOrDefault();
            if (hit is null)
            {
                return null;
            }

            id = hit;
        }

        var languages = Languages(language);
        var entity = (await EntitiesAsync([id], "labels|aliases|claims|sitelinks", languages, cancellationToken).ConfigureAwait(false))
            .Cast<JsonElement?>().FirstOrDefault();
        if (entity is not JsonElement movie || ToCandidate(movie, languages) is not Candidate candidate)
        {
            return null;
        }

        var cast = Claims(movie, "P161").Take(20).ToList();
        var crew = new (string Property, CreditKind Kind)[]
        {
            ("P57", CreditKind.Director), ("P58", CreditKind.Writer), ("P162", CreditKind.Producer)
        };
        var referenced = cast.Select(c => EntityId(Value(c)))
            .Concat(cast.Select(c => EntityId(Qualifier(c, "P453"))))
            .Concat(crew.Select(c => c.Property).Concat(["P136", "P272", "P495"]).SelectMany(p => EntityIds(movie, p)))
            .OfType<string>().Distinct().ToList();

        var display = Languages(language, includeSearchLanguages: false);
        var labels = (await EntitiesAsync(referenced, "labels", display, cancellationToken).ConfigureAwait(false))
            .Select(e => (Id: e.Str("id"), Label: Label(e, display)))
            .Where(x => x.Id is not null && x.Label is not null)
            .ToDictionary(x => x.Id!, x => x.Label!);

        var credits = crew.SelectMany(c => Resolve(EntityIds(movie, c.Property), labels).Select(n => new Credit(n, c.Kind))).ToList();
        foreach (var claim in cast)
        {
            if (EntityId(Value(claim)) is string person && labels.TryGetValue(person, out var name))
            {
                var role = EntityId(Qualifier(claim, "P453")) is string character && labels.TryGetValue(character, out var label)
                    ? label
                    : Qualifier(claim, "P4633")?.GetString();
                credits.Add(new Credit(name, CreditKind.Actor, role));
            }
        }

        // The plot and poster are extras: keep the facts if Wikipedia cannot be reached.
        string? overview = null;
        string? poster = null;
        try
        {
            (overview, poster) = await WikipediaAsync(movie, language, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException)
        {
            logger.LogWarning("Wikipedia lookup failed for {Id}: {Error}", candidate.Id, ex.GetType().Name);
        }
        var dates = Dates(movie).ToList();

        return new MovieDetails(candidate with { Overview = overview, PosterUrl = poster })
        {
            PremiereDate = dates.Count > 0 ? dates.Min() : null,
            Runtime = Minutes(movie),
            Genres = Resolve(EntityIds(movie, "P136"), labels),
            Studios = Resolve(EntityIds(movie, "P272"), labels),
            Countries = Resolve(EntityIds(movie, "P495"), labels),
            Credits = credits
        };
    }

    private static List<string> Resolve(IEnumerable<string> ids, Dictionary<string, string> labels) =>
        ids.Select(labels.GetValueOrDefault).OfType<string>().ToList();

    private static Candidate? ToCandidate(JsonElement entity, IReadOnlyList<string> languages)
    {
        var id = entity.Str("id");
        var title = Label(entity, languages);
        if (id is null || title is null)
        {
            return null;
        }

        var names = new List<string>();
        foreach (var code in languages)
        {
            if (entity.Get("labels")?.Get(code)?.Str("value") is string label)
            {
                names.Add(label);
            }

            names.AddRange(entity.Get("aliases")?.Items(code).Select(a => a.Str("value")).OfType<string>() ?? []);
        }

        var original = Claims(entity, "P1476").Select(c => Value(c)?.Str("text")).FirstOrDefault();
        var dates = Dates(entity).ToList();
        return new Candidate("wikidata", id, title)
        {
            OriginalTitle = original,
            Language = LanguageOf(entity),
            AlternateTitles = names,
            Year = dates.Count > 0 ? dates.Min().Year : null,
            ImdbId = Claims(entity, "P345").Select(c => Value(c)?.GetString()).FirstOrDefault(),
            TmdbId = Claims(entity, "P4947").Select(c => Value(c)?.GetString()).FirstOrDefault()
        };
    }

    private static string? Label(JsonElement entity, IReadOnlyList<string> languages) =>
        languages.Append("mul").Select(code => entity.Get("labels")?.Get(code)?.Str("value")).FirstOrDefault(v => v is not null);

    private static IEnumerable<JsonElement> Claims(JsonElement entity, string property)
    {
        var claims = entity.Get("claims")?.Items(property).Where(c => c.Str("rank") != "deprecated").ToList() ?? [];
        return claims.OrderBy(c => c.Str("rank") == "preferred" ? 0 : 1);
    }

    private static JsonElement? Value(JsonElement claim) => claim.Get("mainsnak")?.Get("datavalue")?.Get("value");

    private static JsonElement? Qualifier(JsonElement claim, string property) =>
        claim.Get("qualifiers")?.Items(property).FirstOrDefault() is { ValueKind: JsonValueKind.Object } snak
            ? snak.Get("datavalue")?.Get("value")
            : null;

    private static string? EntityId(JsonElement? value) => value?.Str("id");

    private static IEnumerable<string> EntityIds(JsonElement entity, string property) =>
        Claims(entity, property).Select(c => EntityId(Value(c))).OfType<string>();

    private static IEnumerable<DateTime> Dates(JsonElement entity)
    {
        foreach (var claim in Claims(entity, "P577"))
        {
            // Form: +2022-09-30T00:00:00Z, with month and day "00" when unknown.
            var time = Value(claim)?.Str("time");
            if (time is null || time.Length < 11 || !int.TryParse(time.AsSpan(1, 4), out var year) || year < 1)
            {
                continue;
            }

            _ = int.TryParse(time.AsSpan(6, 2), out var month);
            _ = int.TryParse(time.AsSpan(9, 2), out var day);
            month = Math.Clamp(month, 1, 12);
            yield return new DateTime(year, month, Math.Clamp(day, 1, DateTime.DaysInMonth(year, month)), 0, 0, 0, DateTimeKind.Utc);
        }
    }

    private static TimeSpan? Minutes(JsonElement movie)
    {
        var value = Claims(movie, "P2047").Select(Value).FirstOrDefault();
        var isMinutes = value?.Str("unit")?.EndsWith("/Q7727", StringComparison.Ordinal) == true;
        return isMinutes && double.TryParse(value?.Str("amount"), NumberStyles.Float, CultureInfo.InvariantCulture, out var minutes) && minutes > 0
            ? TimeSpan.FromMinutes(minutes)
            : null;
    }

    private async Task<(string? Overview, string? Poster)> WikipediaAsync(JsonElement movie, string? language, CancellationToken cancellationToken)
    {
        var wanted = Code(language) ?? "en";
        foreach (var code in new[] { wanted, "en" }.Distinct())
        {
            var title = movie.Get("sitelinks")?.Get(code + "wiki")?.Str("title");
            if (title is null)
            {
                continue;
            }

            // pilicense=any includes film posters, which are mostly non-free images.
            var json = await api.GetJsonAsync(
                $"https://{code}.wikipedia.org/w/api.php?format=json&action=query&prop=extracts%7Cpageimages&exintro=1&explaintext=1&piprop=original&pilicense=any&redirects=1&titles={Uri.EscapeDataString(title)}",
                cancellationToken).ConfigureAwait(false);
            if (json.Get("query")?.Get("pages") is JsonElement pages)
            {
                foreach (var page in pages.EnumerateObject())
                {
                    return (page.Value.Str("extract")?.Trim(), page.Value.Get("original")?.Str("source"));
                }
            }
        }

        return (null, null);
    }

    private async Task<List<JsonElement>> EntitiesAsync(IReadOnlyList<string> ids, string props, IReadOnlyList<string> languages, CancellationToken cancellationToken)
    {
        var result = new List<JsonElement>();

        // The API accepts at most 50 ids per request.
        foreach (var chunk in ids.Chunk(50))
        {
            var json = await api.GetJsonAsync(
                Api + "action=wbgetentities&props=" + Uri.EscapeDataString(props)
                    + "&languages=" + Uri.EscapeDataString(string.Join('|', languages.Append("mul")))
                    + "&ids=" + Uri.EscapeDataString(string.Join('|', chunk)),
                cancellationToken).ConfigureAwait(false);
            if (json.Get("entities") is JsonElement entities)
            {
                result.AddRange(entities.EnumerateObject().Select(p => p.Value));
            }
        }

        return result;
    }

    // The metadata language comes first so that it wins for display titles.
    private List<string> Languages(string? language, bool includeSearchLanguages = true)
    {
        var configured = includeSearchLanguages
            ? configuration().SearchLanguages.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            : [];
        return new[] { language, "en" }.Concat(configured).Select(Code).OfType<string>().Distinct().ToList();
    }

    // Codes end up in host names, so only plain language codes are accepted.
    private static string? Code(string? language)
    {
        var code = language?.Split('-')[0].ToLowerInvariant();
        return code is not null && CodeRegex().IsMatch(code) ? code : null;
    }

    [GeneratedRegex("^[a-z]{2,3}$")]
    private static partial Regex CodeRegex();
}
