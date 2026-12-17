using System.Globalization;
using System.Text;

namespace P2.Ksef;

/// <summary>Proste dopasowanie frazy (bez polskich znaków, z przedrostkiem zamiast fleksji) dla narzędzi plan_kont i mpk.</summary>
public static class Phrase
{
    public static string Normalize(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var decomposed = text.Replace('ł', 'l').Replace('Ł', 'L').Normalize(NormalizationForm.FormD);
        var result = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                result.Append(char.ToLowerInvariant(c));
        }
        return result.ToString();
    }

    public static IReadOnlyList<string> Words(string? text) =>
        [.. Normalize(text).Split([' ', '-', '.', ',', ';', ':', '(', ')', '/', '"', '„', '”', '—', '–'], StringSplitOptions.RemoveEmptyEntries)];

    private static int Score(string text, string? phrase)
    {
        var textWords = Words(text);
        return Words(phrase).Where(s => s.Length >= 2).Count(s =>
        {
            var prefix = s[..Math.Min(5, s.Length)];
            return textWords.Any(t => t.StartsWith(prefix, StringComparison.Ordinal));
        });
    }

    /// <summary>Wszystkie słowa frazy (min. 2 znaki) muszą wystąpić w tekście; pusta fraza pasuje do wszystkiego.</summary>
    public static bool MatchesAll(string text, string? phrase)
    {
        var words = Words(phrase).Where(s => s.Length >= 2).ToList();
        return words.Count == 0 || Score(text, phrase) == words.Count;
    }

    /// <summary>Do <paramref name="max"/> pozycji; pusta fraza zwraca początek listy, dokładny identyfikator ma pierwszeństwo.</summary>
    public static IReadOnlyList<T> Search<T>(IReadOnlyList<T> items, string? phrase, Func<T, string> identifier,
        Func<T, string> text, int max)
    {
        if (string.IsNullOrWhiteSpace(phrase)) return [.. items.Take(max)];

        var exact = items.Where(p => string.Equals(identifier(p), phrase.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
        if (exact.Count > 0) return exact;

        return [.. items
            .Select((p, i) => (Item: p, Score: Score(text(p), phrase), Order: i))
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Order)
            .Take(max)
            .Select(x => x.Item)];
    }
}
