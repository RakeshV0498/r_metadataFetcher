using Jellyfin.Plugin.AnimeFetcher.Sources;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;

namespace Jellyfin.Plugin.AnimeFetcher.Providers;

/// <summary>Posters and banners from AniList, episode thumbnails from ani.zip.</summary>
public class ImageProvider(AnimeFinder finder, EpisodeGuide guide, AniListClient client) : IRemoteImageProvider, IHasOrder
{
    public string Name => Plugin.PluginName;

    public int Order => 100;

    public bool Supports(BaseItem item) => item is Series or Season or Movie or Episode;

    public IEnumerable<ImageType> GetSupportedImages(BaseItem item) => item is Episode ? [ImageType.Primary] : [ImageType.Primary, ImageType.Banner];

    public async Task<IEnumerable<RemoteImageInfo>> GetImages(BaseItem item, CancellationToken cancellationToken)
    {
        if (item is Episode episode)
        {
            var slot = await finder.LocateAsync(episode.Series?.GetProviderId(Plugin.ProviderKey), episode.Path, episode.IndexNumber, cancellationToken).ConfigureAwait(false);
            var details = slot is null ? null : await guide.GetAsync(slot.Entry.Id, slot.EpisodeInEntry, cancellationToken).ConfigureAwait(false);
            return details?.Image is string still
                ? [new RemoteImageInfo { ProviderName = Name, Type = ImageType.Primary, Url = still }]
                : [];
        }

        var anime = item is Season season
            ? await SeasonProvider.EntryAsync(finder, season.Series?.GetProviderId(Plugin.ProviderKey), season.IndexNumber, cancellationToken).ConfigureAwait(false)
            : await finder.GetAsync(item.GetProviderId(Plugin.ProviderKey), cancellationToken).ConfigureAwait(false);

        var images = new List<RemoteImageInfo>();
        if (anime?.Cover is string cover)
        {
            images.Add(new RemoteImageInfo { ProviderName = Name, Type = ImageType.Primary, Url = cover });
        }

        if (anime?.Banner is string banner)
        {
            images.Add(new RemoteImageInfo { ProviderName = Name, Type = ImageType.Banner, Url = banner });
        }

        return images;
    }

    public Task<HttpResponseMessage> GetImageResponse(string url, CancellationToken cancellationToken) => client.GetImageAsync(url, cancellationToken);
}
