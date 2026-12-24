using System.Text.RegularExpressions;
using Jellyfin.Plugin.AnimeFetcher.Sources;

namespace Jellyfin.Plugin.AnimeFetcher.Matching;

/// <summary>Where an episode belongs: the season, its number there, and the AniList entry that holds it.</summary>
public sealed record EpisodeSlot(int Season, int Episode, Anime Entry, int EpisodeInEntry);

/// <summary>
/// AniList has one entry per season (or half season), in a chain of sequels. This groups the chain
/// into seasons as a media library numbers them.
/// </summary>
public static partial class SeasonMap
{
    public static IReadOnlyList<IReadOnlyList<Anime>> Build(IEnumerable<Anime> chain)
    {
        var seasons = new List<List<Anime>>();
        foreach (var entry in chain.Where(a => a.IsSeries))
        {
            // "Part 2" and "Cour 2" continue the season before them.
            if (seasons.Count > 0 && ContinuationRegex().IsMatch((entry.English ?? string.Empty) + " | " + entry.Romaji))
            {
                seasons[^1].Add(entry);
            }
            else
            {
                seasons.Add([entry]);
            }
        }

        return seasons;
    }

    /// <summary>
    /// Places an episode. With no season, the number counts from the first episode of the show.
    /// Returns null when the number does not fit what AniList lists.
    /// </summary>
    public static EpisodeSlot? Resolve(IReadOnlyList<IReadOnlyList<Anime>> seasons, int? season, int episode)
    {
        if (episode < 1 || seasons.Count == 0)
        {
            return null;
        }

        if (season is int s)
        {
            return s >= 1 && s <= seasons.Count ? Within(seasons[s - 1], s, episode) : null;
        }

        var remaining = episode;
        for (var i = 0; i < seasons.Count; i++)
        {
            var slot = Within(seasons[i], i + 1, remaining);
            if (slot is not null)
            {
                return slot;
            }

            // The length of every earlier season must be known to count past it.
            if (seasons[i].Any(a => a.Episodes is null))
            {
                return null;
            }

            remaining -= seasons[i].Sum(a => a.Episodes!.Value);
        }

        return null;
    }

    private static EpisodeSlot? Within(IReadOnlyList<Anime> entries, int season, int episode)
    {
        var before = 0;
        foreach (var entry in entries)
        {
            // A null count means the entry is still airing.
            if (entry.Episodes is not int count || episode - before <= count)
            {
                return new EpisodeSlot(season, episode, entry, episode - before);
            }

            before += count;
        }

        return null;
    }

    [GeneratedRegex(@"\b(Part|Cour)\s*([2-9]|II|III)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ContinuationRegex();
}
