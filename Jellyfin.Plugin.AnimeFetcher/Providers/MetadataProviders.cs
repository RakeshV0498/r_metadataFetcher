using System.Globalization;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.AnimeFetcher.Matching;
using Jellyfin.Plugin.AnimeFetcher.Parsing;
using Jellyfin.Plugin.AnimeFetcher.Sources;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;

namespace Jellyfin.Plugin.AnimeFetcher.Providers;

internal static class Fill
{
    public static string IdOf(this Anime anime) => anime.Id.ToString(CultureInfo.InvariantCulture);

    public static MetadataResult<T> Result<T>(Anime anime, T item, PluginConfiguration configuration)
        where T : BaseItem, new()
    {
        item.Name = anime.Title(configuration.TitleLanguage);
        item.OriginalTitle = anime.Native;
        item.Overview = anime.Overview;
        item.ProductionYear = anime.Year;
        item.PremiereDate = anime.StartDate;
        item.CommunityRating = anime.Rating;
        item.Genres = anime.Genres.ToArray();
        item.Studios = anime.Studios.ToArray();
        item.SetProviderId(Plugin.ProviderKey, anime.IdOf());

        var result = new MetadataResult<T> { Provider = Plugin.PluginName, HasMetadata = true, Item = item };
        foreach (var person in anime.People)
        {
            result.AddPerson(new PersonInfo
            {
                Name = person.Name,
                Role = person.Role ?? string.Empty,
                ImageUrl = person.ImageUrl,
                Type = person.Kind switch
                {
                    "Director" => PersonKind.Director,
                    "Writer" => PersonKind.Writer,
                    _ => PersonKind.Actor
                }
            });
        }

        return result;
    }

    public static IEnumerable<RemoteSearchResult> SearchResults(IEnumerable<Anime> hits, PluginConfiguration configuration) =>
        hits.Select(anime =>
        {
            var result = new RemoteSearchResult
            {
                Name = anime.Title(configuration.TitleLanguage),
                ProductionYear = anime.Year,
                Overview = anime.Overview,
                ImageUrl = anime.Cover,
                SearchProviderName = Plugin.PluginName
            };
            result.SetProviderId(Plugin.ProviderKey, anime.IdOf());
            return result;
        });
}

public class SeriesProvider(AnimeFinder finder, AniListClient client, Func<PluginConfiguration> configuration)
    : IRemoteMetadataProvider<Series, SeriesInfo>, IHasOrder
{
    public string Name => Plugin.PluginName;

    public int Order => 100;

    public async Task<MetadataResult<Series>> GetMetadata(SeriesInfo info, CancellationToken cancellationToken)
    {
        var anime = await finder.GetAsync(info.GetProviderId(Plugin.ProviderKey), cancellationToken).ConfigureAwait(false);
        if (anime is null)
        {
            var match = await finder.FindAsync(AnimeFinder.BuildQuery(info.Name, info.Path, info.Year), false, cancellationToken).ConfigureAwait(false);
            anime = match is null ? null : await finder.FirstSeasonAsync(match, cancellationToken).ConfigureAwait(false);
        }

        return anime is null ? new MetadataResult<Series>() : Fill.Result(anime, new Series(), configuration());
    }

    public async Task<IEnumerable<RemoteSearchResult>> GetSearchResults(SeriesInfo searchInfo, CancellationToken cancellationToken) =>
        Fill.SearchResults(
            await finder.SearchAsync(AnimeFinder.BuildQuery(searchInfo.Name, searchInfo.Path, searchInfo.Year), false, false, cancellationToken).ConfigureAwait(false),
            configuration());

    public Task<HttpResponseMessage> GetImageResponse(string url, CancellationToken cancellationToken) => client.GetImageAsync(url, cancellationToken);
}

public class MovieProvider(AnimeFinder finder, AniListClient client, Func<PluginConfiguration> configuration)
    : IRemoteMetadataProvider<Movie, MovieInfo>, IHasOrder
{
    public string Name => Plugin.PluginName;

    public int Order => 100;

    public async Task<MetadataResult<Movie>> GetMetadata(MovieInfo info, CancellationToken cancellationToken)
    {
        var anime = await finder.GetAsync(info.GetProviderId(Plugin.ProviderKey), cancellationToken).ConfigureAwait(false)
            ?? await finder.FindAsync(AnimeFinder.BuildQuery(info.Name, info.Path, info.Year), true, cancellationToken).ConfigureAwait(false);
        if (anime is null)
        {
            return new MetadataResult<Movie>();
        }

        var result = Fill.Result(anime, new Movie(), configuration());
        result.Item.RunTimeTicks = anime.Minutes is int minutes ? TimeSpan.FromMinutes(minutes).Ticks : null;
        return result;
    }

    public async Task<IEnumerable<RemoteSearchResult>> GetSearchResults(MovieInfo searchInfo, CancellationToken cancellationToken) =>
        Fill.SearchResults(
            await finder.SearchAsync(AnimeFinder.BuildQuery(searchInfo.Name, searchInfo.Path, searchInfo.Year), true, false, cancellationToken).ConfigureAwait(false),
            configuration());

    public Task<HttpResponseMessage> GetImageResponse(string url, CancellationToken cancellationToken) => client.GetImageAsync(url, cancellationToken);
}

public class SeasonProvider(AnimeFinder finder, AniListClient client, Func<PluginConfiguration> configuration)
    : IRemoteMetadataProvider<Season, SeasonInfo>, IHasOrder
{
    public string Name => Plugin.PluginName;

    public int Order => 100;

    public async Task<MetadataResult<Season>> GetMetadata(SeasonInfo info, CancellationToken cancellationToken)
    {
        var entry = await EntryAsync(finder, info.SeriesProviderIds.GetValueOrDefault(Plugin.ProviderKey), info.IndexNumber, cancellationToken).ConfigureAwait(false);
        if (entry is null)
        {
            return new MetadataResult<Season>();
        }

        var result = Fill.Result(entry, new Season(), configuration());

        // Keep Jellyfin's "Season 2" naming.
        result.Item.Name = null;
        result.Item.IndexNumber = info.IndexNumber;
        return result;
    }

    public Task<IEnumerable<RemoteSearchResult>> GetSearchResults(SeasonInfo searchInfo, CancellationToken cancellationToken) =>
        Task.FromResult(Enumerable.Empty<RemoteSearchResult>());

    public Task<HttpResponseMessage> GetImageResponse(string url, CancellationToken cancellationToken) => client.GetImageAsync(url, cancellationToken);

    internal static async Task<Anime?> EntryAsync(AnimeFinder finder, string? seriesId, int? season, CancellationToken cancellationToken)
    {
        var first = await finder.GetAsync(seriesId, cancellationToken).ConfigureAwait(false);
        if (first is null || season is not int number || number < 1)
        {
            return null;
        }

        var seasons = await finder.SeasonsAsync(first, cancellationToken).ConfigureAwait(false);
        return number <= seasons.Count ? seasons[number - 1][0] : null;
    }
}

public class EpisodeProvider(AnimeFinder finder, AniListClient client, Func<PluginConfiguration> configuration)
    : IRemoteMetadataProvider<Episode, EpisodeInfo>, IHasOrder
{
    public string Name => Plugin.PluginName;

    public int Order => 100;

    public async Task<MetadataResult<Episode>> GetMetadata(EpisodeInfo info, CancellationToken cancellationToken)
    {
        var first = await finder.GetAsync(info.SeriesProviderIds.GetValueOrDefault(Plugin.ProviderKey), cancellationToken).ConfigureAwait(false);
        if (first is null)
        {
            return new MetadataResult<Episode>();
        }

        // Read the numbers from the file each time, so that a refresh never renumbers twice.
        var file = AnimeNameParser.Parse(Path.GetFileName(info.Path));
        var folder = AnimeNameParser.Parse(Path.GetFileName(Path.GetDirectoryName(info.Path)));
        var number = file.Episode ?? info.IndexNumber;
        if (number is not int episode)
        {
            return new MetadataResult<Episode>();
        }

        var seasons = await finder.SeasonsAsync(first, cancellationToken).ConfigureAwait(false);
        var stated = file.Season ?? folder.Season;
        var slot = SeasonMap.Resolve(seasons, stated, episode);

        // "Season 2/Show - 30" may count from the first episode of the show rather than of the season.
        if (slot is null && file.Season is null)
        {
            slot = SeasonMap.Resolve(seasons, null, episode);
        }

        if (slot is null)
        {
            return new MetadataResult<Episode>();
        }

        var item = new Episode
        {
            Name = slot.Entry.EpisodeTitles.GetValueOrDefault(slot.EpisodeInEntry),
            RunTimeTicks = slot.Entry.Minutes is int minutes ? TimeSpan.FromMinutes(minutes).Ticks : null
        };
        if (configuration().FixNumbering)
        {
            item.ParentIndexNumber = slot.Season;
            item.IndexNumber = slot.Episode;
        }

        item.SetProviderId(Plugin.ProviderKey, slot.Entry.IdOf());
        return new MetadataResult<Episode> { Provider = Name, HasMetadata = true, Item = item };
    }

    public Task<IEnumerable<RemoteSearchResult>> GetSearchResults(EpisodeInfo searchInfo, CancellationToken cancellationToken) =>
        Task.FromResult(Enumerable.Empty<RemoteSearchResult>());

    public Task<HttpResponseMessage> GetImageResponse(string url, CancellationToken cancellationToken) => client.GetImageAsync(url, cancellationToken);
}
