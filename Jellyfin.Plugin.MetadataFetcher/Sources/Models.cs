using Jellyfin.Plugin.MetadataFetcher.Parsing;

namespace Jellyfin.Plugin.MetadataFetcher.Sources;

/// <summary>A search hit.</summary>
public sealed record Candidate(string Source, string Id, string Title)
{
    public string? OriginalTitle { get; init; }

    public IReadOnlyList<string> AlternateTitles { get; init; } = [];

    public int? Year { get; init; }

    public string? Overview { get; init; }

    public string? PosterUrl { get; init; }

    public string? ImdbId { get; init; }

    public string? TmdbId { get; init; }

    /// <summary>Gets the value stored in the item's provider ids.</summary>
    public string Key => Source + ":" + Id;
}

public enum CreditKind
{
    Actor,
    Director,
    Writer,
    Producer
}

public sealed record Credit(string Name, CreditKind Kind, string? Role = null, string? ImageUrl = null);

/// <summary>Everything a source knows about one film.</summary>
public sealed record MovieDetails(Candidate Match)
{
    public DateTime? PremiereDate { get; init; }

    public string? Tagline { get; init; }

    public double? Rating { get; init; }

    public TimeSpan? Runtime { get; init; }

    public IReadOnlyList<string> Genres { get; init; } = [];

    public IReadOnlyList<string> Studios { get; init; } = [];

    public IReadOnlyList<string> Countries { get; init; } = [];

    public IReadOnlyList<Credit> Credits { get; init; } = [];

    public string? BackdropUrl { get; init; }
}

/// <summary>A movie metadata source.</summary>
public interface IMovieSource
{
    /// <summary>Gets the prefix used in provider ids.</summary>
    string Name { get; }

    bool IsEnabled { get; }

    Task<IReadOnlyList<Candidate>> SearchAsync(TitleQuery query, string? language, CancellationToken cancellationToken);

    /// <summary>Loads a film by this source's own id, or by IMDb id where supported.</summary>
    Task<MovieDetails?> GetDetailsAsync(string id, string? language, CancellationToken cancellationToken);
}
