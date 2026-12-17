using System.Globalization;
using System.Text;

namespace AzureClub.Credit.Agent;

/// <summary>Normalizacja tekstu przed porównaniem cytatu ze stroną dokumentu: białe znaki (w tym NBSP), wielkość liter i postać Unicode.</summary>
public static class QuoteText
{
    public static string Normalize(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";

        var result = new StringBuilder(text.Length);
        var afterSpace = true;
        foreach (var ch in text.Normalize(NormalizationForm.FormC))
        {
            // char.IsWhiteSpace obejmuje NBSP (U+00A0), wąską spację (U+202F) i spacje typograficzne
            if (char.IsWhiteSpace(ch) || ch is '\u200B' or '\uFEFF')
            {
                if (!afterSpace) result.Append(' ');
                afterSpace = true;
                continue;
            }
            result.Append(char.ToLower(ch, CultureInfo.InvariantCulture));
            afterSpace = false;
        }
        return result.ToString().TrimEnd();
    }

    public static bool Contains(string pageText, string quote)
    {
        var sought = Normalize(quote);
        return sought.Length > 0 && Normalize(pageText).Contains(sought, StringComparison.Ordinal);
    }
}
