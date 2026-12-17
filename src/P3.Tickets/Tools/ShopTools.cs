using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using AzureClub.Shared;
using AzureClub.Tickets.Data;
using AzureClub.Tickets.Storage;
using Microsoft.Extensions.AI;

namespace AzureClub.Tickets.Tools;

public sealed record OrderLookupResult(
    [property: JsonPropertyName("znaleziono")] bool Found,
    [property: JsonPropertyName("komunikat")] string? Message,
    [property: JsonPropertyName("zamowienie")] Order? Order);

public sealed record KbHit([property: JsonPropertyName("tytul")] string Title, string Fragment);

public sealed record ReturnResult(string? Rma, string Status);

/// <summary>
/// Narzędzia obsługi klienta. <c>userId</c> pochodzi z domknięcia (z zalogowanej sesji), nigdy z argumentów modelu:
/// zamówienie innego klienta jest nieodróżnialne od nieistniejącego.
/// </summary>
public sealed class ShopTools(ShopData data, ReturnsRegistry returns)
{
    private const int MaxHits = 3;
    private const int MaxFragmentLength = 300;

    public OrderLookupResult LookupOrder(string userId, int orderId)
    {
        var order = data.Orders.FirstOrDefault(z => z.Id == orderId && z.CustomerId == userId);
        return order is null
            ? new OrderLookupResult(false, "nie znaleziono", null)
            : new OrderLookupResult(true, null, order);
    }

    public IReadOnlyList<KbHit> KbSearch(string phrase)
    {
        var stems = Stems(phrase);
        if (stems.Count == 0) return [];

        return data.KnowledgeBase
            .Select((article, index) => (Article: article, Index: index, Points: Score(article, stems)))
            .Where(w => w.Points > 0)
            .OrderByDescending(w => w.Points)
            .ThenBy(w => w.Index)
            .Take(MaxHits)
            .Select(w => new KbHit(w.Article.Title, Fragment(w.Article.Content)))
            .ToList();
    }

    public ReturnResult CreateReturn(string userId, int orderId, string reason)
    {
        if (!LookupOrder(userId, orderId).Found)
            return new ReturnResult(null, "nie_znaleziono");

        var result = returns.Register(orderId, userId, reason);
        return new ReturnResult(result.Rma, result.IsNew ? "zarejestrowany" : "juz_zgloszony");
    }

    /// <summary>Zestaw klienta: <c>lookup_order</c> i <c>kb_search</c> bez pytania, <c>create_return</c> (zapis) dopiero po zgodzie.</summary>
    public IReadOnlyList<AIFunction> ForCustomer(string userId) =>
    [
        Shared.Tools.Define("lookup_order", "Zwraca dane zamówienia zalogowanego klienta (status, daty, kurier) albo „nie znaleziono”.",
            ([Description("numer zamówienia")] int orderId) => LookupOrder(userId, orderId)),
        Shared.Tools.Define("kb_search", "Przeszukuje bazę wiedzy sklepu (zwroty, reklamacje, dostawy) i zwraca do 3 artykułów.",
            ([Description("fraza do wyszukania, np. „zwrot uszkodzonej przesyłki”")] string fraza) => KbSearch(fraza)),
        Shared.Tools.Define("create_return", "Rejestruje zwrot zamówienia klienta i zwraca numer RMA. Operacja zapisu: wymaga zgody klienta.",
            ([Description("numer zamówienia")] int orderId, [Description("krótki powód zwrotu")] string powod) => CreateReturn(userId, orderId, powod),
            readOnly: false),
    ];

    private static int Score(KbArticle article, IReadOnlyList<string> stems)
    {
        var title = Normalize(article.Title);
        var keywords = Normalize(string.Join(' ', article.Keywords));
        var content = Normalize(article.Content);
        return stems.Sum(r => (title.Contains(r, StringComparison.Ordinal) ? 3 : 0)
            + (keywords.Contains(r, StringComparison.Ordinal) ? 2 : 0)
            + (content.Contains(r, StringComparison.Ordinal) ? 1 : 0));
    }

    private static List<string> Stems(string phrase) =>
        Normalize(phrase)
            .Split([' ', ',', '.', ';', ':', '?', '!', '„', '”', '"', '(', ')'], StringSplitOptions.RemoveEmptyEntries)
            .Where(s => s.Length >= 4)
            .Select(s => s[..Math.Min(s.Length, 5)])
            .Distinct()
            .ToList();

    private static string Normalize(string text)
    {
        var parsed = text.ToLower(CultureInfo.GetCultureInfo("pl-PL")).Replace('ł', 'l').Normalize(NormalizationForm.FormD);
        return string.Concat(parsed.Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark));
    }

    private static string Fragment(string content) =>
        content.Length <= MaxFragmentLength ? content : content[..(MaxFragmentLength - 1)].TrimEnd() + "…";
}
