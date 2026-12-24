# r_metadataFetcher

A Jellyfin 10.11 movie metadata plugin for films the usual providers miss: regional films,
messy file names and older titles.

## How it works

1. The file and folder names are cleaned (site names, release tags, quality, language suffixes)
   and split into possible titles and a year.
2. The cleaned titles are first searched with the TMDb plugin already on your server (no key
   needed). On a match only the title, year, plot and ids are set, and TheMovieDb supplies the rest.
3. Otherwise it tries TMDb and OMDb (only with your own API keys), then Wikidata with Wikipedia,
   and still links the result to the server's TMDb record when there is one.
4. A film is applied automatically only when the title and year agree closely and no other
   film fits equally well. Otherwise nothing is changed, and you can use **Identify** to pick one.

## Install

In Jellyfin 10.11:

1. **Dashboard > Plugins > Manage Repositories** (on some versions **Dashboard > Catalog >**
   gear icon), add a repository with this URL:

   `https://raw.githubusercontent.com/RakeshV0498/r_metadataFetcher/main/manifest.json`

2. In the plugin **Catalog**, open **Metadata Fetcher** and choose **Install**.
3. Restart Jellyfin.

Jellyfin downloads without signing in to GitHub, so this GitHub repository must be public.

If you earlier copied the DLL in by hand, delete that `MetadataFetcher_1.0.0.0` folder first.

## Release a new version

Raise `<Version>` in the `.csproj`, set `CHANGELOG` in `scripts/package.py`, then:

```sh
python3 scripts/package.py
```

Commit `manifest.json` and the new zip in `releases/`, and get them onto `main`.

## Set up

1. **Dashboard > Plugins > Metadata Fetcher**: enter API keys if you have them. Under
   **Contact for Wikimedia** you can add an email address or web page; it is sent only to
   Wikipedia and Wikidata, which may limit anonymous clients more strictly.
   Banners, logos and thumbs need a free personal API key from <https://fanart.tv>.
2. **Dashboard > Libraries > (your movie library) > Manage library**: tick **Metadata Fetcher**
   under both metadata downloaders and image fetchers. Under **metadata downloaders**, move it
   **above TheMovieDb**, so TheMovieDb receives the ids it finds in the same refresh. Under
   **image fetchers**, keep it below the built-in providers. Make sure the image types you want
   (Banner, Logo, Thumb) are enabled for the library.
3. Refresh the metadata of films that are missing it, choosing **Search for missing metadata**.

## Find problem movies

**Dashboard > Plugins > Metadata Fetcher > List problem movies** shows films with no TheMovieDb
match, plot or poster, with a button to copy the list. It works on a phone.

## Limits

- Wikimedia rate-limits requests. The plugin paces and retries them, so a large first scan
  can be slow, and some films may need a second refresh.
- A file name without a year is often ambiguous. Naming files `Title (Year).mkv` works best.

## Test

```sh
dotnet test Jellyfin.Plugin.MetadataFetcher.Tests
```

# Anime Fetcher

A second plugin in the same repository URL, for anime series and films, using
[AniList](https://anilist.co) (no key needed).

- Reads fansub style names: `[Group] Title - 57 (1080p) [ABCD1234].mkv`.
- Corrects season and episode numbers: with a 25 episode first season, `Title - 26` becomes
  season 2, episode 1. Files are not renamed.
- Shows English, Romaji or Japanese titles.

Install **Anime Fetcher** from the Catalog. Keep anime in its own library, with one folder per
show, and tick **Anime Fetcher** for Series, Season, Episode (or Movie) metadata and images,
above the other providers.

Episode titles, plots, thumbnails and air dates come from [ani.zip](https://api.ani.zip), a free
community service that may not cover every show. Tick **Anime Fetcher** under **Episode** image
fetchers too. Shows that AniList splits or numbers
differently may need **Identify**.
