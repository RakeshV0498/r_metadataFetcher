using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Jellyfin.Plugin.MetadataFetcher.Sources;
using MediaBrowser.Common.Net;

namespace Jellyfin.Plugin.AnimeFetcher.Sources;

/// <summary>AniList's public GraphQL API: paced, retried when throttled, and cached.</summary>
public sealed class AniListClient(IHttpClientFactory httpClientFactory) : IDisposable
{
    private const string Endpoint = "https://graphql.anilist.co";

    private const string Fields = """
        id format episodes duration averageScore genres synonyms bannerImage
        title { romaji english native }
        description(asHtml: false)
        startDate { year month day }
        coverImage { extraLarge }
        studios(isMain: true) { nodes { name } }
        relations { edges { relationType node { id type format startDate { year month } } } }
        streamingEpisodes { title thumbnail }
        characters(sort: [ROLE, RELEVANCE], perPage: 15) {
          edges { node { name { full } } voiceActors(language: JAPANESE) { name { full } image { medium } } }
        }
        staff(sort: [RELEVANCE], perPage: 12) { edges { role node { name { full } } } }
        """;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ConcurrentDictionary<string, (DateTime Expires, JsonElement Value)> _cache = new();
    private DateTime _next = DateTime.MinValue;

    /// <summary>Gets the time between requests. AniList allows about 30 a minute.</summary>
    public TimeSpan Interval { get; init; } = TimeSpan.FromSeconds(2);

    public async Task<IReadOnlyList<JsonElement>> SearchAsync(string title, CancellationToken cancellationToken)
    {
        var data = await QueryAsync(
            "query ($q: String) { Page(perPage: 15) { media(search: $q, type: ANIME) { " + Fields + " } } }",
            new { q = title },
            cancellationToken).ConfigureAwait(false);
        return data.Get("Page")?.Items("media").ToList() ?? [];
    }

    public async Task<JsonElement?> GetAsync(int id, CancellationToken cancellationToken)
    {
        var data = await QueryAsync(
            "query ($id: Int) { Media(id: $id, type: ANIME) { " + Fields + " } }",
            new { id },
            cancellationToken).ConfigureAwait(false);
        return data.Get("Media") is { ValueKind: JsonValueKind.Object } media ? media : null;
    }

    public async Task<HttpResponseMessage> GetImageAsync(string url, CancellationToken cancellationToken) =>
        await httpClientFactory.CreateClient(NamedClient.Default).GetAsync(new Uri(url), cancellationToken).ConfigureAwait(false);

    public void Dispose() => _gate.Dispose();

    private async Task<JsonElement> QueryAsync(string query, object variables, CancellationToken cancellationToken)
    {
        var body = JsonSerializer.Serialize(new { query, variables });
        if (_cache.TryGetValue(body, out var cached) && cached.Expires > DateTime.UtcNow)
        {
            return cached.Value;
        }

        for (var attempt = 1; ; attempt++)
        {
            await WaitAsync(cancellationToken).ConfigureAwait(false);
            using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
            request.Headers.TryAddWithoutValidation("User-Agent", "JellyfinAnimeFetcher/1.0 (Jellyfin anime metadata plugin)");
            using var response = await httpClientFactory.CreateClient(NamedClient.Default)
                .SendAsync(request, cancellationToken).ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.TooManyRequests && attempt < 4)
            {
                var delay = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(30);
                await Task.Delay(delay < TimeSpan.FromSeconds(90) ? delay : TimeSpan.FromSeconds(90), cancellationToken).ConfigureAwait(false);
                continue;
            }

            // AniList answers 404 for an unknown id.
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return default;
            }

            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
            var data = document.RootElement.Get("data")?.Clone() ?? default;
            if (_cache.Count >= 500)
            {
                _cache.Clear();
            }

            _cache[body] = (DateTime.UtcNow.AddMinutes(30), data);
            return data;
        }
    }

    private async Task WaitAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var wait = _next - DateTime.UtcNow;
            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, cancellationToken).ConfigureAwait(false);
            }

            _next = DateTime.UtcNow + Interval;
        }
        finally
        {
            _gate.Release();
        }
    }
}
