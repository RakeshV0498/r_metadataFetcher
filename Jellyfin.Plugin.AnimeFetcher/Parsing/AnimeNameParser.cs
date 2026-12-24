using System.Globalization;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.MetadataFetcher.Parsing;

namespace Jellyfin.Plugin.AnimeFetcher.Parsing;

/// <summary>What a file or folder name says. Season is null when the name states none.</summary>
public sealed record AnimeName(TitleQuery Query, int? Season, int? Episode);

/// <summary>Reads fansub style names such as "[Group] Title - 57 (1080p) [ABCD1234].mkv".</summary>
public static partial class AnimeNameParser
{
    public static AnimeName Parse(string? name)
    {
        var text = ExtensionRegex().Replace(name ?? string.Empty, string.Empty);

        // Square brackets hold the group, quality and checksum, never the title.
        text = BracketRegex().Replace(text, " ").Replace('_', ' ');
        text = TechnicalRegex().Replace(text, " ");
        text = text.Trim().Contains(' ') ? text : text.Replace('.', ' ');
        text = SpaceRegex().Replace(text, " ").Trim(' ', '-', '.');

        int? season = null;
        int? episode = null;
        var match = SeasonEpisodeRegex().Match(text);
        if (match.Success)
        {
            season = Number(match.Groups["s"]);
            episode = Number(match.Groups["e"]);
            text = text[..match.Index];
        }
        else if ((match = EpisodeRegex().Match(text)).Success)
        {
            episode = Number(match.Groups["e"]);
            text = text[..match.Index];
        }

        var stated = SeasonRegex().Match(text);
        if (stated.Success)
        {
            season ??= Number(stated.Groups["s"].Success ? stated.Groups["s"] : stated.Groups["o"]);
            text = text.Remove(stated.Index, stated.Length);
        }

        return new AnimeName(TitleCleaner.Parse(text.Trim(' ', '-', '.')), season, episode);
    }

    private static int Number(Group group) => int.Parse(group.Value, CultureInfo.InvariantCulture);

    [GeneratedRegex(@"\.(mkv|mp4|avi|m4v|mov|wmv|ts|m2ts|webm|ogm)$", RegexOptions.IgnoreCase)]
    private static partial Regex ExtensionRegex();

    [GeneratedRegex(@"\[[^\]]*\]")]
    private static partial Regex BracketRegex();

    [GeneratedRegex(@"\((?![12]\d{3}\))[^)]*\)|\b(\d{3,4}p|BD|BDRip|WEB[- ]?(DL|Rip)|x26[45]|HEVC|10[- ]?bit|FLAC|AAC|Dual[- ]Audio)\b", RegexOptions.IgnoreCase)]
    private static partial Regex TechnicalRegex();

    [GeneratedRegex(@"\bS(?<s>\d{1,2})[ .]?E(?<e>\d{1,4})(v\d)?\b", RegexOptions.IgnoreCase)]
    private static partial Regex SeasonEpisodeRegex();

    // " - 57", "Episode 57", "EP57", a zero padded "057", or a name that is only a number.
    [GeneratedRegex(@"(\s-\s*|\b(Episode|Ep\.?|E)\s?)(?<e>\d{1,4})(v\d)?(?=$|\s)|(^|\s)(?<e>0\d{1,3})(v\d)?(?=$|\s)|^(?<e>\d{1,4})(v\d)?$", RegexOptions.IgnoreCase)]
    private static partial Regex EpisodeRegex();

    [GeneratedRegex(@"\b(Season\s?(?<s>\d{1,2})|(?<o>\d{1,2})(st|nd|rd|th)\s+Season|S(?<s>\d{1,2}))\b", RegexOptions.IgnoreCase)]
    private static partial Regex SeasonRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex SpaceRegex();
}
