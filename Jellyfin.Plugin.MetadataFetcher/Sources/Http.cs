using System.Net.Http.Headers;
using System.Text.Json;
using MediaBrowser.Common.Net;

namespace Jellyfin.Plugin.MetadataFetcher.Sources;

internal static class Http
{
    // Wikimedia asks automated clients to identify themselves.
    public const string UserAgent = "JellyfinMetadataFetcher/1.0 (Jellyfin movie metadata plugin)";

    public static async Task<JsonElement> GetJsonAsync(
        this IHttpClientFactory factory,
        string url,
        CancellationToken cancellationToken,
        string? bearerToken = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        request.Headers.Accept.ParseAdd("application/json");
        if (bearerToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
        }

        using var response = await factory.CreateClient(NamedClient.Default)
            .SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        return document.RootElement.Clone();
    }
}

internal static class Json
{
    public static JsonElement? Get(this JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : null;

    public static string? Str(this JsonElement element, string name)
    {
        var value = element.Get(name);
        var text = value?.ValueKind switch
        {
            JsonValueKind.String => value.Value.GetString(),
            JsonValueKind.Number => value.Value.GetRawText(),
            _ => null
        };
        return string.IsNullOrWhiteSpace(text) || text == "N/A" ? null : text;
    }

    public static IEnumerable<JsonElement> Items(this JsonElement element, string name) =>
        element.Get(name) is { ValueKind: JsonValueKind.Array } array ? array.EnumerateArray() : [];
}
