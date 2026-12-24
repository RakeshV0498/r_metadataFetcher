using System.Globalization;
using System.Text;
using Jellyfin.Plugin.MetadataFetcher.Parsing;
using Jellyfin.Plugin.MetadataFetcher.Sources;

namespace Jellyfin.Plugin.MetadataFetcher.Matching;

/// <summary>Decides how well a search hit fits a parsed name.</summary>
public static class MatchScorer
{
    private const double WithYearThreshold = 0.82;
    private const double WithoutYearThreshold = 0.92;

    public static double Score(TitleQuery query, Candidate candidate)
    {
        var names = candidate.AlternateTitles.Append(candidate.Title).Append(candidate.OriginalTitle)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .SelectMany(n => WithoutSubtitle(n!))
            .Select(Normalize)
            .ToList();
        var best = 0d;
        foreach (var title in query.Titles.Select(Normalize))
        {
            foreach (var name in names)
            {
                best = Math.Max(best, Similarity(title, name));
            }
        }

        if (query.Year is int year)
        {
            // Two years out is forgiven only for long titles, which are unlikely to be shared by another film.
            var twoYears = query.Titles.Count > 0 && query.Titles[0].Split(' ', StringSplitOptions.RemoveEmptyEntries).Length >= 3 ? 0.12 : 0.5;

            // An entry without a date must not tie with one whose year is confirmed.
            best -= candidate.Year is int found ? Math.Abs(year - found) switch { 0 => 0, 1 => 0.05, 2 => twoYears, _ => 0.5 } : 0.03;
        }

        return best;
    }

    /// <summary>
    /// Returns the candidate that is safe to apply automatically, or null when none is close enough
    /// or two different films fit equally well.
    /// </summary>
    public static Candidate? PickBest(TitleQuery query, IEnumerable<Candidate> candidates)
    {
        var ranked = candidates.Select(c => (Candidate: c, Score: Score(query, c)))
            .OrderByDescending(x => x.Score)
            .ToList();
        if (ranked.Count == 0)
        {
            return null;
        }

        var (best, score) = ranked[0];
        var yearConfirmed = query.Year is not null && best.Year is not null;
        if (score < (yearConfirmed ? WithYearThreshold : WithoutYearThreshold))
        {
            return null;
        }

        var tied = Tied(query, ranked.Select(x => x.Candidate));
        if (tied.Count == 1)
        {
            return best;
        }

        // Several films fit: the language named in the file may single one out.
        var spoken = tied.Where(c => query.Language is not null && c.Language == query.Language).ToList();
        return spoken.Count == 1 ? spoken[0] : null;
    }

    /// <summary>The candidates that fit as well as the best one does.</summary>
    public static IReadOnlyList<Candidate> Tied(TitleQuery query, IEnumerable<Candidate> candidates)
    {
        var ranked = candidates.DistinctBy(c => c.Id).Select(c => (Candidate: c, Score: Score(query, c))).ToList();
        if (ranked.Count == 0)
        {
            return [];
        }

        var top = ranked.Max(x => x.Score);
        return ranked.Where(x => top - x.Score < 0.01).OrderByDescending(x => x.Score).Select(x => x.Candidate).ToList();
    }

    internal static string Normalize(string value)
    {
        var builder = new StringBuilder();
        var latinBase = false;
        foreach (var c in value.Replace("&", " and ", StringComparison.Ordinal).Normalize(NormalizationForm.FormD))
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(c);
            if (category is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark)
            {
                // Drop accents on Latin letters only: in Indic scripts these marks are vowels.
                if (!latinBase)
                {
                    builder.Append(c);
                }

                continue;
            }

            latinBase = c < 0x250;
            if (char.IsLetterOrDigit(c))
            {
                builder.Append(char.ToLowerInvariant(c));
            }
            else if (builder.Length > 0 && builder[^1] != ' ' && c != '\'' && c != '’')
            {
                builder.Append(' ');
            }
        }

        return builder.ToString().Trim().Normalize(NormalizationForm.FormC);
    }

    // "John Wick: Chapter 3 - Parabellum" is also "John Wick: Chapter 3". Only for numbered films:
    // otherwise every "Series - Subtitle" would look like the first film.
    private static IEnumerable<string> WithoutSubtitle(string name)
    {
        yield return name;
        var dash = name.IndexOf(" - ", StringComparison.Ordinal);
        if (dash > 0 && name[..dash].Any(char.IsDigit))
        {
            yield return name[..dash];
        }
    }

    // "The Hangover Part II" and "Hangover 2" are written the same way before comparing.
    private static string Canonical(string value)
    {
        var words = value.Split(' ').Select(w => w switch
        {
            "ii" => "2", "iii" => "3", "iv" => "4", "vi" => "6", "vii" => "7", "viii" => "8", "ix" => "9", _ => w
        }).ToList();
        var kept = words.Where(w => w is not ("the" or "part")).ToList();
        return string.Join(' ', kept.Count > 0 ? kept : words);
    }

    // The same words in another order or spacing: "Salaar Cease Fire Part 1", "Salaar Part 1 Ceasefire".
    private static bool SameWords(string a, string b)
    {
        var rest = a.Replace(" ", string.Empty, StringComparison.Ordinal);
        var words = b.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        foreach (var word in words.OrderByDescending(w => w.Length))
        {
            var at = rest.IndexOf(word, StringComparison.Ordinal);
            if (at < 0)
            {
                return false;
            }

            rest = rest.Remove(at, word.Length).Insert(at, "|");
        }

        return words.Length >= 3 && rest.All(c => c == '|');
    }

    private static double Similarity(string a, string b)
    {
        a = Canonical(a);
        b = Canonical(b);

        // Different numbers mean a different film, e.g. a sequel.
        if (Numbers(a) != Numbers(b))
        {
            return 0;
        }

        var reordered = SameWords(a, b);
        a = a.Replace(" ", string.Empty, StringComparison.Ordinal);
        b = b.Replace(" ", string.Empty, StringComparison.Ordinal);
        if (a.Length == 0 || b.Length == 0)
        {
            return 0;
        }

        var letters = 1d - ((double)Distance(a, b) / Math.Max(a.Length, b.Length));

        if (reordered)
        {
            letters = Math.Max(letters, 0.95);
        }

        // Spellings that sound the same count as nearly identical, but below an exact match.
        return a.Length >= 4 && Sound(a) == Sound(b) ? Math.Max(letters, 0.95) : letters;
    }

    // Folds the choices made when Indian languages are written in Latin letters.
    private static string Sound(string value)
    {
        foreach (var (from, to) in new[] { ("zh", "l"), ("th", "t"), ("dh", "d"), ("bh", "b"), ("kh", "k"), ("gh", "g"), ("sh", "s"), ("ee", "i"), ("oo", "u"), ("ae", "e"), ("w", "v") })
        {
            value = value.Replace(from, to, StringComparison.Ordinal);
        }

        var builder = new StringBuilder(value.Length);
        foreach (var c in value)
        {
            if (builder.Length == 0 || builder[^1] != c || char.IsDigit(c))
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }

    private static string Numbers(string value) =>
        string.Join(',', value.Split(' ').Where(w => w.All(char.IsDigit)).Order(StringComparer.Ordinal));

    private static int Distance(string a, string b)
    {
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var diagonal = row[0];
            row[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var above = row[j];
                row[j] = Math.Min(Math.Min(row[j] + 1, row[j - 1] + 1), diagonal + (a[i - 1] == b[j - 1] ? 0 : 1));
                diagonal = above;
            }
        }

        return row[b.Length];
    }
}
