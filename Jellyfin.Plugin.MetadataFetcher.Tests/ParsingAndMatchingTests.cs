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

    [Theory]
    [InlineData("www.1TamilMV.cz - Leo (2023) Tamil HQ HDRip.mkv", "Leo")]
    [InlineData("TamilRockers.ws - Kaithi 2019.mkv", "Kaithi")]
    [InlineData("1TamilBlasters - Jailer (2023).mkv", "Jailer")]
    [InlineData("Moviesda.vip_Asuran_2019.mp4", "Asuran")]
    [InlineData("Isaimini.co - Maanagaram (2017).mkv", "Maanagaram")]
    [InlineData("@TamilMovies - Karnan (2021).mkv", "Karnan")]
    [InlineData("[www.site.com] Soodhu Kavvum 2013.mkv", "Soodhu Kavvum")]
    [InlineData("SomeSite.in - Pizza (2012).mkv", "Pizza")]
    [InlineData("Catch.Me.If.You.Can.2002.mkv", "Catch Me If You Can")]
    [InlineData("Made.in.China.2019.mkv", "Made in China")]
    public void Parse_IgnoresDownloadSites(string name, string title) =>
        Assert.Equal(title, TitleCleaner.Parse(name).Titles[0]);

    [Theory]
    [InlineData("Lucia Kannada 720p.mkv", "kn")]
    [InlineData("Ghilli_[2004]_Tamil_1080p.mp4", "ta")]
    [InlineData("Hindi Medium (2017).mkv", null)]
    [InlineData("Leo (2023) Tamil + Telugu + Hindi.mkv", null)]
    public void Parse_ReadsStatedLanguage(string name, string? language) =>
        Assert.Equal(language, TitleCleaner.Parse(name).Language);

    [Theory]
    [InlineData("Vazhakku", "Vaalakku")]
    [InlineData("Thamirabharani", "Thaamirabharani")]
    [InlineData("Pudhu Pettai", "Pudu Petai")]
    public void Score_TreatsSameSoundingSpellingsAsClose(string file, string found) =>
        Assert.True(MatchScorer.Score(new TitleQuery([file], 2000), new Candidate("x", "1", found) { Year = 2000 }) >= 0.9);

    [Fact]
    public void PickBest_UsesLanguageOnlyToBreakTies()
    {
        Candidate[] remakes =
        [
            new("x", "1", "Ghajini") { Year = 2005, Language = "ta" },
            new("x", "2", "Ghajini") { Year = 2005, Language = "hi" }
        ];
        var query = new TitleQuery(["Ghajini"], 2005);

        Assert.Null(MatchScorer.PickBest(query, remakes));
        Assert.Equal("1", MatchScorer.PickBest(query with { Language = "ta" }, remakes)?.Id);
        // A dubbed copy of the only film found is still that film.
        Assert.Equal("2", MatchScorer.PickBest(query with { Language = "ta" }, remakes.Skip(1))?.Id);
    }

    [Theory]
    [InlineData("The.A.Team.EXTENDED.2010.720p.mp4", "The A Team")]
    [InlineData("Panchamirtham Tamil Full Movie HD _ Jayaram, Saranya Mohan #latesttamilmovies.mp4", "Panchamirtham")]
    public void Parse_DropsUploadWords(string name, string title) =>
        Assert.Equal(title, TitleCleaner.Parse(name).Titles[0]);

    [Theory]
    [InlineData("Jurassic Park III The Lost World (2001).mkv", "Jurassic Park III")]
    [InlineData("Spy Kids 1 (2001).mp4", "Spy Kids")]
    [InlineData("Saw.I.2004.mp4", "Saw")]
    public void Parse_OffersTitleWithoutExtras(string name, string title) =>
        Assert.Contains(title, TitleCleaner.Parse(name).Titles);

    [Theory]
    [InlineData("The Hang Over 2", 2011, "The Hangover Part II", 2011)]
    [InlineData("John Wick Chapter 3", 2017, "John Wick: Chapter 3 - Parabellum", 2019)]
    [InlineData("Salaar Cease Fire - Part 1", 2023, "Salaar: Part 1 - Ceasefire", 2023)]
    public void PickBest_AcceptsOtherWaysOfWritingATitle(string file, int year, string found, int foundYear) =>
        Assert.NotNull(MatchScorer.PickBest(new TitleQuery([file], year), [new Candidate("x", "1", found) { Year = foundYear }]));

    [Theory]
    [InlineData("Mission Impossible", 2018, "Mission: Impossible - Fallout", 2018)]
    [InlineData("The Hangover", 2009, "The Hangover Part II", 2011)]
    public void PickBest_DoesNotTakeASequelForTheFirstFilm(string file, int year, string found, int foundYear) =>
        Assert.Null(MatchScorer.PickBest(new TitleQuery([file], year), [new Candidate("x", "1", found) { Year = foundYear }]));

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
    [InlineData("Fear", 2025, "Fear", 2023)]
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
