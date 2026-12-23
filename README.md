# r_metadataFetcher

A Jellyfin 10.11 movie metadata plugin for films the usual providers miss: regional films,
messy file names and older titles.

## How it works

1. The file and folder names are cleaned (site names, release tags, quality, language suffixes)
   and split into possible titles and a year.
2. Sources are tried in order: TMDb, OMDb, then Wikidata with Wikipedia.
   TMDb and OMDb are skipped unless you enter an API key.
3. A film is applied automatically only when the title and year agree closely and no other
   film fits equally well. Otherwise nothing is changed, and you can use **Identify** to pick one.

## Install

Build (.NET SDK 9 or newer):

```sh
dotnet publish Jellyfin.Plugin.MetadataFetcher -c Release -o dist
```

Copy `dist/Jellyfin.Plugin.MetadataFetcher.dll` into a new folder
`plugins/MetadataFetcher_1.0.0.0/` inside Jellyfin's data directory
(`/config/plugins/` in the official Docker image), then restart Jellyfin.

## Set up

1. **Dashboard > Plugins > Metadata Fetcher**: enter API keys if you have them. Under
   **Contact for Wikimedia** you can add an email address or web page; it is sent only to
   Wikipedia and Wikidata, which may limit anonymous clients more strictly.
2. **Dashboard > Libraries > (your movie library) > Manage library**: tick **Metadata Fetcher**
   under both metadata downloaders and image fetchers, and move it **below** the built-in
   providers so that it only fills what they leave empty.
3. Refresh the metadata of films that are missing it, choosing **Search for missing metadata**.

## Limits

- Wikimedia rate-limits requests. The plugin paces and retries them, so a large first scan
  can be slow, and some films may need a second refresh.
- A file name without a year is often ambiguous. Naming files `Title (Year).mkv` works best.

## Test

```sh
dotnet test Jellyfin.Plugin.MetadataFetcher.Tests
```
