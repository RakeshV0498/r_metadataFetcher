using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.MetadataFetcher.Parsing;

/// <summary>Possible titles (best first) and release year read from a name.</summary>
public sealed record TitleQuery(IReadOnlyList<string> Titles, int? Year)
{
    /// <summary>
    /// Gets the language the file name states, as a two letter code. Only a hint between equal matches:
    /// a dubbed copy states the dubbed language.
    /// </summary>
    public string? Language { get; init; }

    /// <summary>
    /// The title written with other common transliterations, e.g. "Thamirabharani" as "Thaamirabharani".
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

        var swapped = new[]
        {
            ("th", "t"), ("t(?!h)", "th"), ("dh", "d"), ("d(?!h)", "dh"), ("zh", "l"), ("l", "zh"),
            ("ee", "i"), ("i", "ee"), ("oo", "u"), ("u", "oo"), ("w", "v"), ("v", "w")
        }.Select(x => Regex.Replace(title, x.Item1, x.Item2, RegexOptions.IgnoreCase));

        // Two words that are one in the database: "Hang Over", "Body Guard".
        var words = title.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var joined = Enumerable.Range(0, Math.Max(0, words.Length - 1))
            .Where(i => words[i].All(char.IsLetter) && words[i + 1].All(char.IsLetter))
            .Select(i => string.Join(' ', words.Take(i).Append(words[i] + words[i + 1].ToLowerInvariant()).Concat(words.Skip(i + 2))))
            .Take(4);

        // Capped, because each spelling is another search.
        return joined.Concat(lengthened.Prepend(shortened)).Concat(swapped)
            .Where(t => !t.Equals(title, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(18);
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

        // Underscores first, so that a site name next to one is seen as a word.
        text = text.Replace('_', ' ');
        text = SiteRegex().Replace(text, " ");
        text = HashtagRegex().Replace(text, " ");
        text = text.Trim(' ', '-', '.');
        text = LeadingTagRegex().Replace(text, string.Empty);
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

        var cleaned = SpaceRegex().Replace(SiteRegex().Replace(name?.Replace('_', ' ') ?? string.Empty, " "), " ");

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

        // A language word that is part of the title ("Hindi Medium") says nothing about the file.
        var stated = LanguageWordRegex().Matches(cleaned)
            .Select(x => x.Value.ToLowerInvariant())
            .Where(word => titles.Count == 0 || !titles[0].Contains(word, StringComparison.OrdinalIgnoreCase))
            .Distinct()
            .ToList();

        // Names often add a subtitle or a "1" that databases lack.
        foreach (var title in titles.ToList())
        {
            var sequel = SequelRegex().Match(title);
            if (sequel.Success)
            {
                Add(titles, sequel.Groups["main"].Value);
            }

            Add(titles, FirstPartRegex().Replace(title, string.Empty));
        }

        return new TitleQuery(titles, year)
        {
            Language = stated.Count == 1 ? LanguageCodes.GetValueOrDefault(stated[0]) : null
        };
    }

    // "Jurassic Park III The Lost World": everything up to the sequel number.
    [GeneratedRegex(@"^(?<main>.*\p{L}.*?\s([2-9]|II|III|IV|VI|VII|VIII))\s+\p{L}.*$")]
    private static partial Regex SequelRegex();

    // "Spy Kids 1", "Saw I": the first film is listed without a number.
    [GeneratedRegex(@"(?<=\p{L}{2,})\s(1|I)$")]
    private static partial Regex FirstPartRegex();

    [GeneratedRegex(@"#\w+")]
    private static partial Regex HashtagRegex();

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

    // Download sites: "www." names, any name with an unmistakable domain ending, a name with a short
    // ending only when a dash follows ("site.in - "), well known sites, and "@channel" handles.
    [GeneratedRegex(
        @"\bwww\.[a-z0-9-]+(\.[a-z]{2,10})+"
        + @"|\b[a-z0-9-]+\.(com|net|org|info|xyz|vip|ws|cz)\b"
        + @"|^\s*[a-z0-9-]+\.(co|in|me|to|cc|pw|top|fun|buzz|life|mx|app|run|tv|pro|li)\s*-\s"
        + @"|\b\d*(tamilmv|tamilblasters|tamilrockers|isaimini|isaidub|moviesda|tamilyogi|tamilgun|movierulz|kuttymovies|jiorockers|filmyzilla|vegamovies)(\.(com|net|org|info|xyz|vip|ws|cz|co|in|me|to|cc|pw))*\b"
        + @"|@\w+",
        RegexOptions.IgnoreCase)]
    private static partial Regex SiteRegex();

    private static readonly Dictionary<string, string> LanguageCodes = new(StringComparer.Ordinal)
    {
        ["tamil"] = "ta", ["telugu"] = "te", ["kannada"] = "kn", ["malayalam"] = "ml", ["hindi"] = "hi",
        ["english"] = "en", ["bengali"] = "bn", ["marathi"] = "mr", ["punjabi"] = "pa", ["gujarati"] = "gu",
        ["korean"] = "ko", ["japanese"] = "ja", ["chinese"] = "zh"
    };

    [GeneratedRegex(@"(?<![\p{L}])(tamil|telugu|kannada|malayalam|hindi|english|bengali|marathi|punjabi|gujarati|korean|japanese|chinese)(?![\p{L}])", RegexOptions.IgnoreCase)]
    private static partial Regex LanguageWordRegex();

    [GeneratedRegex(@"^\s*(\[[^\]]*\]|\{[^}]*\})[\s\-_.]*(?=\S)")]
    private static partial Regex LeadingTagRegex();

    [GeneratedRegex(@"(?<=\w{2})\.(?=\w{2})")]
    private static partial Regex MultiDotRegex();

    [GeneratedRegex(@"[\(\[\{]?\b(?<year>(19|20)\d{2})\b[\)\]\}]?")]
    private static partial Regex YearRegex();

    [GeneratedRegex(
        @"(?<![\p{L}\p{N}])(\d{3,4}p|4k|uhd|web[- ]?dl|web[- ]?rip|hd[- ]?rip|blu[- ]?ray|b[dr][- ]?rip|dvd[- ]?(rip|scr)|pre[- ]?dvd|hd[- ]?tv|hd[- ]?cam|cam[- ]?rip|true[- ]?hd|x26[45]|h ?26[45]|hevc|xvid|aac|ac3|dd[p+]?[ .]?5[ .]1|10bit|hdr|remux|proper|repack|unrated|esubs?|untouched|extended|remastered|director'?s[- ]cut|theatrical|full[- ]movie|dubbed|watch[- ]online|hd|\d+(\.\d+)? ?[gm]b)(?![\p{L}\p{N}])",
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
