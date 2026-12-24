using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.MetadataFetcher.Parsing;

/// <summary>Possible titles (best first) and release year read from a name.</summary>
public sealed record TitleQuery(IReadOnlyList<string> Titles, int? Year)
{
    /// <summary>
    /// The same title with long vowels written the other way, e.g. "Thamirabharani" as "Thaamirabharani".
    /// </summary>
    public IEnumerable<string> RespelledTitles()
    {
        if (Year is null || Titles.Count == 0)
        {
            return [];
        }

        var title = Titles[0];
        var shortened = title;
        foreach (var (from, to) in new[] { ("aa", "a"), ("ee", "e"), ("oo", "o"), ("ae", "e") })
        {
            shortened = shortened.Replace(from, to, StringComparison.OrdinalIgnoreCase);
        }

        // One "a" lengthened at a time, starting from the front.
        var lengthened = Enumerable.Range(0, title.Length)
            .Where(i => title[i] is 'a' or 'A'
                && (i == 0 || title[i - 1] is not ('a' or 'A'))
                && (i == title.Length - 1 || title[i + 1] is not ('a' or 'A')))
            .Take(4)
            .Select(i => title.Insert(i + 1, "a"));

        return lengthened.Prepend(shortened).Where(t => !t.Equals(title, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Shorter search strings, for when a search finds nothing because one word is spelled differently
    /// (common with transliterated titles). Hits must still be scored against the full titles.
    /// </summary>
    public IEnumerable<string> ShortenedTitles()
    {
        // Without a year to narrow the results, a single word matches far too much.
        var words = Year is null || Titles.Count == 0 ? [] : Titles[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length < 2)
        {
            return [];
        }

        var prefixes = Enumerable.Range(1, words.Length - 1).Reverse().Select(n => string.Join(' ', words.Take(n)));
        return prefixes.Take(2).Append(words[0]).Append(words[^1]).Where(w => w.Length >= 3).Distinct(StringComparer.OrdinalIgnoreCase);
    }
}

/// <summary>Turns release style file names into searchable titles.</summary>
public static partial class TitleCleaner
{
    private static readonly string[] VideoExtensions =
        [".mkv", ".mp4", ".avi", ".m4v", ".mov", ".wmv", ".ts", ".m2ts", ".mpg", ".mpeg", ".iso", ".webm", ".flv"];

    public static TitleQuery Parse(string? name, int? knownYear = null)
    {
        var text = name?.Trim() ?? string.Empty;
        var extension = VideoExtensions.FirstOrDefault(e => text.EndsWith(e, StringComparison.OrdinalIgnoreCase));
        if (extension is not null)
        {
            text = text[..^extension.Length];
        }

        text = SiteRegex().Replace(text, " ");
        text = LeadingTagRegex().Replace(text, string.Empty);
        text = text.Replace('_', ' ');
        // Dots separate words only in names that have no spaces; otherwise keep "Mr. X".
        text = text.Trim().Contains(' ') ? MultiDotRegex().Replace(text, " ") : text.Replace('.', ' ');
        text = text.Trim(' ', '-', '.');

        // The last year that is not the start of the name, so "1917 (2019)" and "2012 2009" work.
        var year = knownYear;
        var yearMatch = YearRegex().Matches(text).LastOrDefault(m => m.Index > 0);
        if (yearMatch is not null)
        {
            year ??= int.Parse(yearMatch.Groups["year"].Value, System.Globalization.CultureInfo.InvariantCulture);
            text = text[..yearMatch.Index];
        }

        var tag = ReleaseTagRegex().Matches(text).FirstOrDefault(m => m.Index > 0);
        if (tag is not null)
        {
            text = text[..tag.Index];
        }

        var bracketed = BracketRegex().Matches(text).Select(m => m.Groups["inner"].Value).ToList();
        var main = BracketRegex().Replace(text, " ");

        var titles = new List<string>();
        foreach (var part in AkaRegex().Split(main).Concat(bracketed))
        {
            var title = Tidy(part);
            var withoutLanguage = Tidy(TrailingLanguageRegex().Replace(title, string.Empty));

            // A bracket or suffix naming only a language is not a title.
            if (LanguageOnlyRegex().IsMatch(title) || ReleaseTagRegex().IsMatch(title) && ReleaseTagRegex().Match(title).Index == 0 && bracketed.Contains(part))
            {
                continue;
            }

            Add(titles, withoutLanguage);
            Add(titles, title);
        }

        foreach (var title in titles.ToList())
        {
            var dash = title.IndexOf(" - ", StringComparison.Ordinal);
            if (dash > 0)
            {
                Add(titles, Tidy(title[..dash]));
            }
        }

        return new TitleQuery(titles, year);
    }

    private static void Add(List<string> titles, string title)
    {
        if (title.Length > 0 && !titles.Contains(title, StringComparer.OrdinalIgnoreCase))
        {
            titles.Add(title);
        }
    }

    private static string Tidy(string value) =>
        SpaceRegex().Replace(value, " ").Trim(' ', '-', '.', ',', '|', '+', '(', ')', '[', ']', '{', '}', ':');

    private const string Languages =
        "hindi|kannada|tamil|telugu|malayalam|bengali|marathi|punjabi|gujarati|english|korean|japanese|chinese|multi|dual audio";

    [GeneratedRegex(@"\bwww\.[a-z0-9-]+(\.[a-z]{2,10})+|\b[a-z0-9-]+\.(com|net|org|info)\b", RegexOptions.IgnoreCase)]
    private static partial Regex SiteRegex();

    [GeneratedRegex(@"^\s*(\[[^\]]*\]|\{[^}]*\})[\s\-_.]*(?=\S)")]
    private static partial Regex LeadingTagRegex();

    [GeneratedRegex(@"(?<=\w{2})\.(?=\w{2})")]
    private static partial Regex MultiDotRegex();

    [GeneratedRegex(@"[\(\[\{]?\b(?<year>(19|20)\d{2})\b[\)\]\}]?")]
    private static partial Regex YearRegex();

    [GeneratedRegex(
        @"(?<![\p{L}\p{N}])(\d{3,4}p|4k|uhd|web[- ]?dl|web[- ]?rip|hd[- ]?rip|blu[- ]?ray|b[dr][- ]?rip|dvd[- ]?(rip|scr)|pre[- ]?dvd|hd[- ]?tv|hd[- ]?cam|cam[- ]?rip|true[- ]?hd|x26[45]|h ?26[45]|hevc|xvid|aac|ac3|dd[p+]?[ .]?5[ .]1|10bit|hdr|remux|proper|repack|unrated|esubs?|untouched|\d+(\.\d+)? ?[gm]b)(?![\p{L}\p{N}])",
        RegexOptions.IgnoreCase)]
    private static partial Regex ReleaseTagRegex();

    [GeneratedRegex(@"\ba\.?k\.?a\b\.?|\|", RegexOptions.IgnoreCase)]
    private static partial Regex AkaRegex();

    [GeneratedRegex(@"[\(\[\{](?<inner>[^\)\]\}]*)[\)\]\}]?")]
    private static partial Regex BracketRegex();

    [GeneratedRegex(@"[\s\-\+]+(" + Languages + @")([\s\-\+]+(" + Languages + @"))*\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex TrailingLanguageRegex();

    [GeneratedRegex(@"^((" + Languages + @")[\s\-\+,]*)+$", RegexOptions.IgnoreCase)]
    private static partial Regex LanguageOnlyRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex SpaceRegex();
}
