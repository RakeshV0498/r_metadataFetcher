using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.MetadataFetcher.Sources;

namespace Jellyfin.Plugin.AnimeFetcher.Sources;

public sealed record Person(string Name, string Kind, string? Role = null, string? ImageUrl = null);

/// <summary>One AniList entry: usually a single season, or a film.</summary>
public sealed partial record Anime(int Id)
{
    public string? Format { get; init; }

    public string? Romaji { get; init; }

    public string? English { get; init; }

    public string? Native { get; init; }

    public IReadOnlyList<string> Synonyms { get; init; } = [];

    public DateTime? StartDate { get; init; }

    public int? Year { get; init; }

    public int? Episodes { get; init; }

    public int? Minutes { get; init; }

    public float? Rating { get; init; }

    public string? Overview { get; init; }

    public string? Cover { get; init; }

    public string? Banner { get; init; }

    public IReadOnlyList<string> Genres { get; init; } = [];

    public IReadOnlyList<string> Studios { get; init; } = [];

    public IReadOnlyList<Person> People { get; init; } = [];

    public IReadOnlyDictionary<int, string> EpisodeTitles { get; init; } = new Dictionary<int, string>();

    public int? Sequel { get; init; }

    public int? Prequel { get; init; }

    public bool IsSeries => Format is "TV" or "TV_SHORT" or "ONA";

    public string Title(string language) => (language switch
    {
        "Native" => Native,
        "Romaji" => Romaji,
        _ => English
    }) ?? Romaji ?? English ?? Native ?? string.Empty;

    public Candidate ToCandidate(string language) => new("anilist", Id.ToString(System.Globalization.CultureInfo.InvariantCulture), Title(language))
    {
        AlternateTitles = new[] { Romaji, English, Native }.Concat(Synonyms).OfType<string>().ToList(),
        Year = Year,
        Overview = Overview,
        PosterUrl = Cover
    };

    public static Anime? From(JsonElement media)
    {
        if (!int.TryParse(media.Str("id"), out var id))
        {
            return null;
        }

        var title = media.Get("title");
        var start = media.Get("startDate");
        var year = Int(start, "year");
        var month = Int(start, "month");
        var day = Int(start, "day");

        var people = new List<Person>();
        foreach (var edge in media.Get("characters")?.Items("edges") ?? [])
        {
            var actor = edge.Items("voiceActors").FirstOrDefault();
            if (actor.ValueKind == JsonValueKind.Object && actor.Get("name")?.Str("full") is string name)
            {
                people.Add(new Person(name, "Actor", edge.Get("node")?.Get("name")?.Str("full"), actor.Get("image")?.Str("medium")));
            }
        }

        foreach (var edge in media.Get("staff")?.Items("edges") ?? [])
        {
            var kind = edge.Str("role") switch
            {
                "Director" => "Director",
                "Original Creator" or "Original Story" or "Series Composition" or "Script" or "Screenplay" => "Writer",
                _ => null
            };
            if (kind is not null && edge.Get("node")?.Get("name")?.Str("full") is string name)
            {
                people.Add(new Person(name, kind));
            }
        }

        // Sequels usually repeat the first season's episode list, so only a first entry's list is used.
        var titles = new Dictionary<int, string>();
        var prequel = Related(media, "PREQUEL");
        foreach (var episode in prequel is null ? media.Items("streamingEpisodes") : [])
        {
            var match = EpisodeTitleRegex().Match(episode.Str("title") ?? string.Empty);
            if (match.Success && int.TryParse(match.Groups["n"].Value, out var number))
            {
                titles.TryAdd(number, match.Groups["t"].Value.Trim());
            }
        }

        var description = media.Str("description");
        return new Anime(id)
        {
            Format = media.Str("format"),
            Romaji = title?.Str("romaji"),
            English = title?.Str("english"),
            Native = title?.Str("native"),
            Synonyms = media.Items("synonyms").Select(s => s.GetString()).OfType<string>().ToList(),
            Year = year,
            StartDate = year is int y && month is int m && day is int d ? new DateTime(y, m, d, 0, 0, 0, DateTimeKind.Utc) : null,
            Episodes = Int(media, "episodes"),
            Minutes = Int(media, "duration"),
            Rating = Int(media, "averageScore") is int score ? score / 10f : null,
            Overview = description is null ? null : WebUtility.HtmlDecode(TagRegex().Replace(description, string.Empty)).Trim(),
            Cover = media.Get("coverImage")?.Str("extraLarge"),
            Banner = media.Str("bannerImage"),
            Genres = media.Items("genres").Select(g => g.GetString()).OfType<string>().ToList(),
            Studios = media.Get("studios")?.Items("nodes").Select(n => n.Str("name")).OfType<string>().ToList() ?? [],
            People = people,
            EpisodeTitles = titles,
            Sequel = Related(media, "SEQUEL"),
            Prequel = prequel
        };
    }

    // Prefer a related TV entry over an OVA or film, then the earliest.
    private static int? Related(JsonElement media, string type) =>
        (media.Get("relations")?.Items("edges") ?? [])
            .Where(e => e.Str("relationType") == type && e.Get("node")?.Str("type") == "ANIME")
            .Select(e => e.Get("node")!.Value)
            .OrderBy(n => n.Str("format") is "TV" or "TV_SHORT" or "ONA" ? 0 : 1)
            .ThenBy(n => Int(n.Get("startDate"), "year") ?? int.MaxValue)
            .Select(n => Int(n, "id"))
            .FirstOrDefault();

    private static int? Int(JsonElement? element, string name) =>
        element is JsonElement value && int.TryParse(value.Str(name), out var number) ? number : null;

    [GeneratedRegex(@"^Episode\s+(?<n>\d+)\s*-\s*(?<t>.+)$")]
    private static partial Regex EpisodeTitleRegex();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex TagRegex();
}
