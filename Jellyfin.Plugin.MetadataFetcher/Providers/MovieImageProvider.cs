using Jellyfin.Plugin.MetadataFetcher.Matching;
using Jellyfin.Plugin.MetadataFetcher.Sources;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;

namespace Jellyfin.Plugin.MetadataFetcher.Providers;

/// <summary>Posters, backdrops, banners, logos and thumbs for films the plugin can identify.</summary>
public class MovieImageProvider(MovieFinder finder, FanartSource fanart, ApiClient api) : IRemoteImageProvider, IHasOrder
{
    public string Name => Plugin.PluginName;

    public int Order => 100;

    public bool Supports(BaseItem item) => item is Movie;

    public IEnumerable<ImageType> GetSupportedImages(BaseItem item) =>
        [ImageType.Primary, ImageType.Backdrop, ImageType.Banner, ImageType.Logo, ImageType.Thumb, ImageType.Art];

    public async Task<IEnumerable<RemoteImageInfo>> GetImages(BaseItem item, CancellationToken cancellationToken)
    {
        var info = ((Movie)item).GetLookupInfo();
        var details = await finder.FindAsync(info, cancellationToken).ConfigureAwait(false);
        var images = new List<RemoteImageInfo>();
        images.AddRange(await fanart.GetImagesAsync(
            info.GetProviderId(MetadataProvider.Tmdb) ?? details?.Match.TmdbId,
            info.GetProviderId(MetadataProvider.Imdb) ?? details?.Match.ImdbId,
            info.MetadataLanguage,
            cancellationToken).ConfigureAwait(false));

        if (details?.Match.PosterUrl is string poster)
        {
            images.Add(new RemoteImageInfo { ProviderName = Name, Type = ImageType.Primary, Url = poster });
        }

        if (details?.BackdropUrl is string backdrop)
        {
            images.Add(new RemoteImageInfo { ProviderName = Name, Type = ImageType.Backdrop, Url = backdrop });
        }

        return images;
    }

    public Task<HttpResponseMessage> GetImageResponse(string url, CancellationToken cancellationToken) =>
        api.SendAsync(url, null, cancellationToken);
}
