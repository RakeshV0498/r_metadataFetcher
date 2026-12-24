using System.Net;
using System.Text;
using Jellyfin.Plugin.AnimeFetcher.Matching;
using Jellyfin.Plugin.AnimeFetcher.Parsing;
using Jellyfin.Plugin.AnimeFetcher.Sources;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.AnimeFetcher.Tests;

public class AnimeTests
{
    [Theory]
    [InlineData("[SubsPlease] Sousou no Frieren - 12 (1080p) [ABCD1234].mkv", "Sousou no Frieren", null, 12)]
    [InlineData("[Group] Attack on Titan - 57 [720p].mkv", "Attack on Titan", null, 57)]
    [InlineData("Attack.on.Titan.S03E05.1080p.WEB-DL.mkv", "Attack on Titan", 3, 5)]
    [InlineData("Mob Psycho 100 - 03v2.mkv", "Mob Psycho 100", null, 3)]
    [InlineData("Jujutsu Kaisen 2nd Season - 04.mkv", "Jujutsu Kaisen", 2, 4)]
    [InlineData("[x]_One_Piece_Episode_1071_[1080p].mp4", "One Piece", null, 1071)]
    [InlineData("Mob Psycho 100.mkv", "Mob Psycho 100", null, null)]
    [InlineData("Your Name (2016) [1080p].mkv", "Your Name", null, null)]
    public void Parse_ReadsFansubNames(string name, string title, int? season, int? episode)
    {
        var parsed = AnimeNameParser.Parse(name);

        Assert.Equal(title, parsed.Query.Titles[0]);
        Assert.Equal(season, parsed.Season);
        Assert.Equal(episode, parsed.Episode);
    }

    private static readonly IReadOnlyList<IReadOnlyList<Anime>> Seasons = SeasonMap.Build(
    [
        new Anime(1) { Format = "TV", Romaji = "Show", Episodes = 25 },
        new Anime(2) { Format = "OVA", Romaji = "Show OVA", Episodes = 2 },
        new Anime(3) { Format = "TV", Romaji = "Show Season 2", Episodes = 12 },
        new Anime(4) { Format = "TV", Romaji = "Show Season 3", Episodes = 12 },
        new Anime(5) { Format = "TV", Romaji = "Show Season 3 Part 2", Episodes = 10 },
        new Anime(6) { Format = "TV", Romaji = "Show Final", Episodes = null }
    ]);

    [Theory]
    [InlineData(null, 25, 1, 25, 1, 25)]
    [InlineData(null, 26, 2, 1, 3, 1)]
    [InlineData(null, 57, 3, 20, 5, 8)]
    [InlineData(null, 60, 4, 1, 6, 1)]
    [InlineData(3, 13, 3, 13, 5, 1)]
    [InlineData(2, 5, 2, 5, 3, 5)]
    public void Resolve_PlacesEpisodes(int? season, int episode, int expectedSeason, int expectedEpisode, int entry, int inEntry)
    {
        var slot = SeasonMap.Resolve(Seasons, season, episode);

        Assert.NotNull(slot);
        Assert.Equal((expectedSeason, expectedEpisode, entry, inEntry), (slot.Season, slot.Episode, slot.Entry.Id, slot.EpisodeInEntry));
    }

    [Theory]
    [InlineData(2, 13)]
    [InlineData(9, 1)]
    public void Resolve_RefusesNumbersThatDoNotFit(int? season, int episode) =>
        Assert.Null(SeasonMap.Resolve(Seasons, season, episode));

    [Fact]
    public async Task Finder_UsesAnyTitleAndShowsTheChosenLanguage()
    {
        const string Response = """
            {"data":{"Page":{"media":[{"id":16498,"format":"TV","episodes":25,
              "title":{"romaji":"Shingeki no Kyojin","english":"Attack on Titan","native":"進撃の巨人"},
              "startDate":{"year":2013,"month":4,"day":7},"description":"Humanity<br> fights.","averageScore":85,
              "streamingEpisodes":[{"title":"Episode 2 - That Day"}]}]}}}
            """;
        var configuration = new PluginConfiguration { TitleLanguage = "English" };
        using var client = new AniListClient(new FakeFactory(Response)) { Interval = TimeSpan.Zero };
        var finder = new AnimeFinder(client, () => configuration, NullLogger<AnimeFinder>.Instance);

        var anime = await finder.FindAsync(AnimeFinder.BuildQuery("Shingeki no Kyojin", null, null), false, CancellationToken.None);

        Assert.NotNull(anime);
        Assert.Equal("Attack on Titan", anime.Title(configuration.TitleLanguage));
        Assert.Equal("Humanity fights.", anime.Overview);
        Assert.Equal(8.5f, anime.Rating);
        Assert.Equal("That Day", anime.EpisodeTitles[2]);
    }

    [Fact]
    public async Task Finder_PrefersTheFilmOverASameNamedShort()
    {
        const string Response = """
            {"data":{"Page":{"media":[
              {"id":1,"format":"SPECIAL","title":{"romaji":"Advert"},"synonyms":["Your Name."],"startDate":{"year":2016}},
              {"id":2,"format":"MOVIE","title":{"romaji":"Kimi no Na wa.","english":"Your Name."},"startDate":{"year":2016}}]}}}
            """;
        using var client = new AniListClient(new FakeFactory(Response)) { Interval = TimeSpan.Zero };
        var finder = new AnimeFinder(client, () => new PluginConfiguration(), NullLogger<AnimeFinder>.Instance);

        var anime = await finder.FindAsync(AnimeFinder.BuildQuery("Your Name", null, 2016), true, CancellationToken.None);

        Assert.Equal(2, anime?.Id);
    }

    [Theory]
    [InlineData("", "Ep title")]
    [InlineData(""","relations":{"edges":[{"relationType":"PREQUEL","node":{"id":9,"type":"ANIME","format":"TV"}}]}""", null)]
    public void EpisodeTitles_AreTrustedOnlyForAFirstEntry(string relations, string? expected)
    {
        using var json = System.Text.Json.JsonDocument.Parse("""{"id":1,"streamingEpisodes":[{"title":"Episode 1 - Ep title"}]""" + relations + "}");

        Assert.Equal(expected, Anime.From(json.RootElement)?.EpisodeTitles.GetValueOrDefault(1));
    }

    [Fact]
    public async Task EpisodeGuide_ReadsAnEpisode()
    {
        const string Response = """
            {"episodes":{"1":{"title":{"en":"Beast Titan","ja":"獣の巨人"},"summary":"A wall.\nSource: crunchyroll","airdate":"2017-04-01",
              "runtime":24,"rating":"7.85","image":"https://artworks.thetvdb.com/x.jpg"}}}
            """;
        var guide = new EpisodeGuide(new FakeFactory(Response), () => new PluginConfiguration(), NullLogger<EpisodeGuide>.Instance);

        var episode = await guide.GetAsync(20958, 1, CancellationToken.None);

        Assert.Equal("Beast Titan", episode?.Title);
        Assert.Equal("A wall.", episode?.Overview);
        Assert.Equal(new DateTime(2017, 4, 1), episode?.AirDate);
        Assert.Equal(24, episode?.Minutes);
        Assert.Null(await guide.GetAsync(20958, 2, CancellationToken.None));
    }

    [Fact]
    public async Task Finder_StartsFromTheFirstSeasonWhateverIdIsSaved()
    {
        var factory = new FakeFactory(string.Empty, body => body.Contains("\"id\":2", StringComparison.Ordinal)
            ? """{"data":{"Media":{"id":2,"format":"TV","episodes":12,"relations":{"edges":[{"relationType":"PREQUEL","node":{"id":1,"type":"ANIME","format":"TV"}}]}}}}"""
            : """{"data":{"Media":{"id":1,"format":"TV","episodes":25,"relations":{"edges":[{"relationType":"SEQUEL","node":{"id":2,"type":"ANIME","format":"TV"}}]}}}}""");
        using var client = new AniListClient(factory) { Interval = TimeSpan.Zero };
        var finder = new AnimeFinder(client, () => new PluginConfiguration(), NullLogger<AnimeFinder>.Instance);

        var slot = await finder.LocateAsync("2", "/anime/Show/Show - 26.mkv", null, CancellationToken.None);

        Assert.Equal((2, 1), (slot?.Season, slot?.Episode));
    }

    private sealed class FakeFactory(string response, Func<string, string>? byBody = null) : HttpMessageHandler, IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(this, false);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var text = byBody is null ? response : byBody(await request.Content!.ReadAsStringAsync(cancellationToken));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8, "application/json") };
        }
    }
}
