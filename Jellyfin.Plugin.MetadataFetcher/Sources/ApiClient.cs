using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Jellyfin.Plugin.MetadataFetcher.Configuration;
using MediaBrowser.Common.Net;

namespace Jellyfin.Plugin.MetadataFetcher.Sources;

/// <summary>Shared HTTP access: identifies the plugin, paces Wikimedia calls, retries when throttled and caches answers.</summary>
public sealed class ApiClient(IHttpClientFactory httpClientFactory, Func<PluginConfiguration> configuration) : IDisposable
{
    private const int MaxAttempts = 4;
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(60);

    private readonly SemaphoreSlim _wikimediaGate = new(1, 1);
    private readonly ConcurrentDictionary<string, (DateTime Expires, JsonElement Value)> _cache = new();
    private DateTime _nextWikimediaRequest = DateTime.MinValue;

    /// <summary>Gets the minimum time between two Wikimedia requests.</summary>
    public TimeSpan WikimediaInterval { get; init; } = TimeSpan.FromSeconds(1);

    // Wikimedia asks automated clients to identify themselves and to give a way to reach the operator.
    private string UserAgent
    {
        get
        {
            var contact = new string(configuration().ContactInfo.Where(c => c is >= ' ' and <= '~' and not '(' and not ')').ToArray()).Trim();
            return "JellyfinMetadataFetcher/1.0 (" + (contact.Length > 0 ? contact + "; " : string.Empty) + "Jellyfin movie metadata plugin)";
        }
    }

    public async Task<JsonElement> GetJsonAsync(string url, CancellationToken cancellationToken, string? bearerToken = null)
    {
        if (_cache.TryGetValue(url, out var cached) && cached.Expires > DateTime.UtcNow)
        {
            return cached.Value;
        }

        using var response = await SendAsync(url, bearerToken, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        var value = document.RootElement.Clone();

        // A library scan only needs recent answers, so the cache is simply emptied when it grows.
        if (_cache.Count >= 500)
        {
            _cache.Clear();
        }

        _cache[url] = (DateTime.UtcNow + CacheLifetime, value);
        return value;
    }

    /// <summary>Sends a GET request. The caller disposes the response.</summary>
    public async Task<HttpResponseMessage> SendAsync(string url, string? bearerToken, CancellationToken cancellationToken)
    {
        var host = new Uri(url).Host;
        var isWikimedia = new[] { ".wikidata.org", ".wikipedia.org", ".wikimedia.org" }
            .Any(domain => ("." + host).EndsWith(domain, StringComparison.OrdinalIgnoreCase));

        for (var attempt = 1; ; attempt++)
        {
            if (isWikimedia)
            {
                await WaitForTurnAsync(cancellationToken).ConfigureAwait(false);
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            if (bearerToken is not null)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
            }

            var response = await httpClientFactory.CreateClient(NamedClient.Default)
                .SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.TooManyRequests || attempt == MaxAttempts)
            {
                return response;
            }

            // Back off further each time: a server's one second hint is often too short.
            var delay = (response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(5)) + TimeSpan.FromSeconds(3 * (attempt - 1));
            response.Dispose();
            await Task.Delay(delay < MaxRetryDelay ? delay : MaxRetryDelay, cancellationToken).ConfigureAwait(false);
        }
    }

    public void Dispose() => _wikimediaGate.Dispose();

    private async Task WaitForTurnAsync(CancellationToken cancellationToken)
    {
        await _wikimediaGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var wait = _nextWikimediaRequest - DateTime.UtcNow;
            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, cancellationToken).ConfigureAwait(false);
            }

            _nextWikimediaRequest = DateTime.UtcNow + WikimediaInterval;
        }
        finally
        {
            _wikimediaGate.Release();
        }
    }
}
