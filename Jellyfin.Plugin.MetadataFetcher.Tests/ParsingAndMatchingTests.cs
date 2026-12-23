using Jellyfin.Plugin.MetadataFetcher.Matching;
using Jellyfin.Plugin.MetadataFetcher.Parsing;
using Jellyfin.Plugin.MetadataFetcher.Sources;
using Xunit;

namespace Jellyfin.Plugin.MetadataFetcher.Tests;

public class ParsingAndMatchingTests
{
    [Theory]
    [InlineData("Kantara.2022.1080p.WEB-DL.x264.mkv", "Kantara", 2022)]
    [InlineData("www.SomeSite.com - Kirik Party (2016) Kannada HDRip 700MB.mkv", "Kirik Party", 2016)]
    [InlineData("[TamilRips] Vikram_Vedha_2017_Tamil_BluRay.mp4", "Vikram Vedha", 2017)]
    [InlineData("Lucia Kannada 720p DVDRip.avi", "Lucia", null)]
    [InlineData("1917.2019.2160p.UHD.mkv", "1917", 2019)]
    [InlineData("Mayabazar (1957)", "Mayabazar", 1957)]
    [InlineData("Hindi Medium (2017).mkv", "Hindi Medium", 2017)]
    [InlineData("Cam (2018).mkv", "Cam", 2018)]
    [InlineData("Ulidavaru Kandanthe [2014] [Kannada].mkv", "Ulidavaru Kandanthe", 2014)]
    public void Parse_ReadsTitleAndYear(string name, string title, int? year)
    {
        var query = TitleCleaner.Parse(name);

        Assert.Equal(title, query.Titles[0]);
        Assert.Equal(year, query.Year);
    }

    [Fact]
    public void Parse_OffersAlternateTitles()
    {
        var query = TitleCleaner.Parse("Drishya aka Drishyam (Visual) 2014");

        Assert.Equal(["Drishya", "Drishyam", "Visual"], query.Titles);
    }

    [Fact]
    public void PickBest_AcceptsSpellingDifferenceWhenYearAgrees()
    {
        var best = MatchScorer.PickBest(
            new TitleQuery(["Ulidavaru Kandante"], 2014),
            [new Candidate("x", "1", "Ulidavaru Kandanthe") { Year = 2014 }]);

        Assert.NotNull(best);
    }

    [Theory]
    [InlineData("K.G.F Chapter 1", 2018, "K.G.F: Chapter 2", 2018)]
    [InlineData("Don", 2006, "Don", 1978)]
    [InlineData("Lucia", 2013, "Lucky", 2013)]
    public void PickBest_RejectsDifferentFilms(string title, int year, string found, int foundYear)
    {
        var best = MatchScorer.PickBest(
            new TitleQuery([title], year),
            [new Candidate("x", "1", found) { Year = foundYear }]);

        Assert.Null(best);
    }

    [Fact]
    public void PickBest_PrefersConfirmedYearOverUndatedEntry()
    {
        var best = MatchScorer.PickBest(
            new TitleQuery(["Sathi Leelavathi"], 1936),
            [new Candidate("x", "1", "Sathi Leelavathi"), new Candidate("x", "2", "Sathi Leelavathi") { Year = 1936 }]);

        Assert.Equal("2", best?.Id);
    }

    [Fact]
    public void PickBest_RejectsAmbiguityWithoutYear()
    {
        var best = MatchScorer.PickBest(
            new TitleQuery(["Don"], null),
            [new Candidate("x", "1", "Don") { Year = 1978 }, new Candidate("x", "2", "Don") { Year = 2006 }]);

        Assert.Null(best);
    }

    [Fact]
    public void Normalize_KeepsIndicVowelSigns()
    {
        Assert.NotEqual(MatchScorer.Normalize("ಕಾಂತಾರ"), MatchScorer.Normalize("ಕತರ"));
        Assert.Equal("amelie", MatchScorer.Normalize("Amélie"));
    }
}
