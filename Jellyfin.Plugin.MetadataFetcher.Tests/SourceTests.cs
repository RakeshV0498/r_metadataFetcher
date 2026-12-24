using System.Net;
using System.Text;
using Jellyfin.Plugin.MetadataFetcher.Configuration;
using Jellyfin.Plugin.MetadataFetcher.Matching;
using Jellyfin.Plugin.MetadataFetcher.Sources;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.MetadataFetcher.Tests;

/// <summary>Runs the sources against hand written responses in the APIs' documented shapes.</summary>
public class SourceTests
{
    private const string Film = """
        {"entities":{"Q1":{"id":"Q1",
          "labels":{"en":{"value":"Kantara"},"kn":{"value":"ಕಾಂತಾರ"}},
          "sitelinks":{"enwiki":{"title":"Kantara (film)"}},
          "claims":{
            "P577":[{"rank":"normal","mainsnak":{"datavalue":{"value":{"time":"+2022-09-30T00:00:00Z"}}}}],
            "P57":[{"rank":"normal","mainsnak":{"datavalue":{"value":{"id":"Q2"}}}}],
            "P161":[{"rank":"normal","mainsnak":{"datavalue":{"value":{"id":"Q2"}}},
                     "qualifiers":{"P4633":[{"datavalue":{"value":"Shiva"}}]}}],
            "P345":[{"rank":"normal","mainsnak":{"datavalue":{"value":"tt0000001"}}}],
            "P2047":[{"rank":"normal","mainsnak":{"datavalue":{"value":{"amount":"+148","unit":"http://www.wikidata.org/entity/Q7727"}}}}]
          }}}}
        """;

    private static string Wikidata(Uri uri)
    {
        var url = Uri.UnescapeDataString(uri.ToString());
        if (uri.Host == "en.wikipedia.org")
        {
            return """{"query":{"pages":{"5":{"extract":"A village story.","original":{"source":"https://upload.wikimedia.org/p.jpg"}}}}}""";
        }

        if (url.Contains("list=search", StringComparison.Ordinal))
        {
            return """{"query":{"search":[{"title":"Q1"}]}}""";
        }

        return url.Contains("ids=Q2", StringComparison.Ordinal)
            ? """{"entities":{"Q2":{"id":"Q2","labels":{"en":{"value":"Rishab Shetty"}}}}}"""
            : Film;
    }

    private static MovieFinder Finder(Func<Uri, string> respond, PluginConfiguration configuration)
    {
        var api = new ApiClient(new FakeFactory(respond), () => configuration) { WikimediaInterval = TimeSpan.Zero };
        IMovieSource[] sources =
        [
            new TmdbSource(api, () => configuration),
            new OmdbSource(api, () => configuration),
            new WikidataSource(api, () => configuration, NullLogger<WikidataSource>.Instance)
        ];
        return new MovieFinder(sources, NullLogger<MovieFinder>.Instance);
    }

    [Fact]
    public async Task Wikidata_FillsMovieFromMessyFileName()
    {
        var finder = Finder(Wikidata, new PluginConfiguration());
        var info = new MovieInfo { Name = "Kantara 1080p", Path = "/media/Movies/Kantara.2022.WEB-DL.mkv", MetadataLanguage = "en" };

        var details = await finder.FindAsync(info, CancellationToken.None);

        Assert.NotNull(details);
        Assert.Equal("Kantara", details.Match.Title);
        Assert.Equal("A village story.", details.Match.Overview);
        Assert.Equal("tt0000001", details.Match.ImdbId);
        Assert.Equal(new DateTime(2022, 9, 30), details.PremiereDate);
        Assert.Equal(TimeSpan.FromMinutes(148), details.Runtime);
        Assert.Contains(details.Credits, c => c is { Name: "Rishab Shetty", Kind: CreditKind.Director });
        Assert.Contains(details.Credits, c => c is { Kind: CreditKind.Actor, Role: "Shiva" });
    }

    [Fact]
    public async Task Wikidata_KeepsFactsWhenWikipediaFails()
    {
        var finder = Finder(
            uri => uri.Host == "en.wikipedia.org" ? throw new HttpRequestException("throttled") : Wikidata(uri),
            new PluginConfiguration());

        var details = await finder.FindAsync(new MovieInfo { Name = "Kantara", Year = 2022 }, CancellationToken.None);

        Assert.Equal("tt0000001", details?.Match.ImdbId);
        Assert.Null(details?.Match.Overview);
    }

    [Fact]
    public async Task FailingSource_FallsThroughToNext()
    {
        var finder = Finder(
            uri => uri.Host == "api.themoviedb.org" ? throw new HttpRequestException("down") : Wikidata(uri),
            new PluginConfiguration { TmdbApiKey = "key" });

        var details = await finder.FindAsync(new MovieInfo { Name = "Kantara", Year = 2022 }, CancellationToken.None);

        Assert.Equal("wikidata:Q1", details?.Match.Key);
    }

    [Fact]
    public async Task UnknownImdbId_IsNotReplacedByTitleGuess()
    {
        var finder = Finder(
            uri => Uri.UnescapeDataString(uri.ToString()).Contains("P345=", StringComparison.Ordinal) ? """{"query":{"search":[]}}""" : Wikidata(uri),
            new PluginConfiguration());
        var info = new MovieInfo { Name = "Kantara", Year = 2022 };
        info.SetProviderId(MetadataProvider.Imdb, "tt9999999");

        Assert.Null(await finder.FindAsync(info, CancellationToken.None));
    }

    [Fact]
    public async Task Tmdb_MatchesThroughAlternativeTitle()
    {
        var finder = Finder(
            uri => uri.AbsolutePath switch
            {
                "/3/search/movie" => """{"results":[{"id":7,"title":"The Lost Village","release_date":"2010-01-01"}]}""",
                "/3/movie/7/alternative_titles" => """{"titles":[{"title":"Kaanada Ooru"}]}""",
                "/3/movie/7" => """{"id":7,"title":"The Lost Village","release_date":"2010-01-01","runtime":100}""",
                _ => throw new HttpRequestException(uri.AbsolutePath)
            },
            new PluginConfiguration { TmdbApiKey = "key", EnableWikidata = false });

        var details = await finder.FindAsync(new MovieInfo { Name = "Kaanada Ooru", Year = 2010 }, CancellationToken.None);

        Assert.Equal("7", details?.Match.TmdbId);
    }

    [Fact]
    public async Task Omdb_ReadsDetails()
    {
        var finder = Finder(
            uri => uri.Query.Contains("&s=", StringComparison.Ordinal) || uri.Query.Contains("&type=", StringComparison.Ordinal)
                ? """{"Search":[{"imdbID":"tt1","Title":"Old Film","Year":"1960"}]}"""
                : """{"imdbID":"tt1","Title":"Old Film","Year":"1960","Plot":"N/A","Runtime":"90 min","Director":"A, B"}""",
            new PluginConfiguration { OmdbApiKey = "key", EnableWikidata = false });

        var details = await finder.FindAsync(new MovieInfo { Name = "Old Film (1960)" }, CancellationToken.None);

        Assert.NotNull(details);
        Assert.Null(details.Match.Overview);
        Assert.Equal(TimeSpan.FromMinutes(90), details.Runtime);
        Assert.Equal(2, details.Credits.Count);
    }

    [Fact]
    public async Task ServerTmdb_MatchesMessyFileName()
    {
        var finder = ServerFinder(new FakeServerTmdb(info => info.Name == "Kantara" ? [Hit("7", "Kantara", 2022)] : []), Wikidata);
        var info = new MovieInfo { Name = "Kantara 1080p", Path = "/m/Kantara.2022.WEB-DL.mkv" };

        var details = await finder.FindAsync(info, CancellationToken.None);

        Assert.Equal("server-tmdb:7", details?.Match.Key);
        Assert.Equal("7", details?.Match.TmdbId);
    }

    [Fact]
    public async Task ServerTmdb_FindsDifferentlySpelledTitle()
    {
        // As TMDb does: nothing for a misspelled word, hits for the word that is right.
        var finder = ServerFinder(
            new FakeServerTmdb(info => info.GetProviderId(MetadataProvider.Tmdb) == "2" ? [Hit("2", "Mounam Pesiyadhe", 2002)] : info.Name == "Mounam" ? [Hit("1", "Mounamelanoye", 2002), Hit("2", "Mounam Pesiyadhe", 2002)] : []),
            _ => throw new HttpRequestException("not needed"));
        var info = new MovieInfo { Name = "Mounam Pesiyadhae (2002) Tamil Remastered HQ HDRip - 1080p - HEVC" };

        var details = await finder.FindAsync(info, CancellationToken.None);

        Assert.Equal("2", details?.Match.TmdbId);
    }

    [Fact]
    public async Task ServerTmdb_FindsOneWordTitleWithLongVowel()
    {
        var finder = ServerFinder(
            new FakeServerTmdb(info => info.GetProviderId(MetadataProvider.Tmdb) == "3" || info.Name == "Thaamirabharani"
                ? [Hit("3", "Thaamirabharani", 2007)]
                : []),
            _ => throw new HttpRequestException("not needed"));
        var info = new MovieInfo { Name = "Thamirabharani_[2007]_Tamil_1080p_HD_AVC_3_6GB_HD_720" };

        var details = await finder.FindAsync(info, CancellationToken.None);

        Assert.Equal("3", details?.Match.TmdbId);
    }

    [Theory]
    [InlineData("Surya's Saturday (2024)", "Saripodhaa Sanivaaram", 2024, true)]
    [InlineData("Saturday (2024)", "Saripodhaa Sanivaaram", 2024, false)]
    [InlineData("Surya's Saturday (2024)", "Something Else", 2019, false)]
    public async Task ServerTmdb_TrustsSoleHitOnlyForLongTitlesNearTheYear(string name, string found, int year, bool matches)
    {
        var finder = ServerFinder(new FakeServerTmdb(_ => [Hit("9", found, year)]), _ => """{"query":{"search":[]}}""");

        var details = await finder.FindAsync(new MovieInfo { Name = name }, CancellationToken.None);

        Assert.Equal(matches, details is not null);
    }

    [Fact]
    public async Task ServerTmdb_ReplacesOtherTitleThroughImdbId()
    {
        var finder = ServerFinder(
            new FakeServerTmdb(info => info.GetProviderId(MetadataProvider.Imdb) == "tt0000001" ? [Hit("7", "Kantara: A Legend", 2022)] : []),
            Wikidata);

        var details = await finder.FindAsync(new MovieInfo { Name = "Kantara", Year = 2022 }, CancellationToken.None);

        Assert.Equal("Kantara: A Legend", details?.Match.Title);
        Assert.Equal("tt0000001", details?.Match.ImdbId);
    }

    [Fact]
    public async Task ServerTmdb_KeepsOtherMatchWhenTmdbHasNothing()
    {
        var finder = ServerFinder(new FakeServerTmdb(_ => []), Wikidata);

        var details = await finder.FindAsync(new MovieInfo { Name = "Kantara", Year = 2022 }, CancellationToken.None);

        Assert.Equal("wikidata:Q1", details?.Match.Key);
    }

    [Fact]
    public async Task Fanart_MapsImageTypesAndPrefersLanguage()
    {
        using var api = new ApiClient(
            new FakeFactory(_ => """
                {"moviebanner":[{"url":"http://assets.fanart.tv/de.jpg","lang":"de","likes":"9"},{"url":"http://assets.fanart.tv/en.jpg","lang":"en","likes":"1"}],
                 "hdmovielogo":[{"url":"https://assets.fanart.tv/logo.png","lang":"en","likes":"2"}],
                 "moviethumb":[{"url":"https://assets.fanart.tv/thumb.jpg","lang":"00","likes":"0"}]}
                """),
            () => new PluginConfiguration());
        var fanart = new FanartSource(api, () => new PluginConfiguration { FanartApiKey = "key" }, NullLogger<FanartSource>.Instance);

        var images = await fanart.GetImagesAsync("7", null, "en", CancellationToken.None);

        Assert.Equal([ImageType.Banner, ImageType.Banner, ImageType.Logo, ImageType.Thumb], images.Select(i => i.Type));
        Assert.Equal("https://assets.fanart.tv/en.jpg", images[0].Url);
        Assert.Null(images[3].Language);
    }

    private static RemoteSearchResult Hit(string id, string name, int year)
    {
        var result = new RemoteSearchResult { Name = name, ProductionYear = year };
        result.SetProviderId(MetadataProvider.Tmdb, id);
        return result;
    }

    private static MovieFinder ServerFinder(IServerTmdb server, Func<Uri, string> respond)
    {
        var configuration = new PluginConfiguration();
        var api = new ApiClient(new FakeFactory(respond), () => configuration) { WikimediaInterval = TimeSpan.Zero };
        IMovieSource[] sources =
        [
            new ServerTmdbSource(server, () => configuration),
            new WikidataSource(api, () => configuration, NullLogger<WikidataSource>.Instance)
        ];
        return new MovieFinder(sources, NullLogger<MovieFinder>.Instance);
    }

    private sealed class FakeServerTmdb(Func<MovieInfo, RemoteSearchResult[]> respond) : IServerTmdb
    {
        public Task<IEnumerable<RemoteSearchResult>> SearchAsync(MovieInfo info, CancellationToken cancellationToken) =>
            Task.FromResult<IEnumerable<RemoteSearchResult>>(respond(info));
    }

    [Fact]
    public async Task ApiClient_RetriesWhenThrottledThenCaches()
    {
        var calls = 0;
        var factory = new FakeFactory(_ => """{"ok":true}""", () => ++calls == 1);
        using var api = new ApiClient(factory, () => new PluginConfiguration()) { WikimediaInterval = TimeSpan.Zero };

        await api.GetJsonAsync("https://www.wikidata.org/x", CancellationToken.None);
        await api.GetJsonAsync("https://www.wikidata.org/x", CancellationToken.None);

        Assert.Equal(2, calls);
    }

    private sealed class FakeFactory(Func<Uri, string> respond, Func<bool>? throttle = null) : HttpMessageHandler, IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(this, false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (throttle?.Invoke() == true)
            {
                var limited = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                limited.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.Zero);
                return Task.FromResult(limited);
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(respond(request.RequestUri!), Encoding.UTF8, "application/json")
            });
        }
    }
}
