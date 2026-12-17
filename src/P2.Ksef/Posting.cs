using System.ComponentModel;
using System.Text.Json.Serialization;

namespace P2.Ksef;

public sealed record PostingLine(
    [property: JsonPropertyName("nrWiersza"), Description("Numer wiersza faktury (NrWierszaFa), od 1.")] int LineNumber,
    [property: JsonPropertyName("konto"), Description("Numer konta z planu kont, np. 402-03.")] string Account,
    [property: Description("Kod MPK z listy MPK (np. IT) wynikający z opisu pozycji albo z historii dostawcy; podawaj go także dla konta, które MPK nie wymaga; pusty tylko gdy dział nie wynika z żadnego źródła, a konto MPK nie wymaga.")] string Mpk,
    [property: JsonPropertyName("kategoria"), Description("Krótka kategoria kosztu, np. sprzęt, licencje, szkolenia.")] string Category,
    [property: JsonPropertyName("kwotaNetto"), Description("Kwota netto pozycji w zł: dokładnie P_11 wiersza faktury.")] decimal NetAmount,
    [property: JsonPropertyName("uzasadnienie"), Description("Jedno–dwa zdania uzasadnienia wyboru konta i MPK.")] string Justification,
    [property: JsonPropertyName("zrodla"), Description("Źródła decyzji: historia:<data>, polityka:<reguła>, opis.")] IReadOnlyList<string> Sources);

public sealed record Posting(
    [property: JsonPropertyName("numerFaktury"), Description("Numer faktury, np. FA/2026/11/0147.")] string InvoiceNumber,
    [property: JsonPropertyName("pozycje"), Description("Dokładnie jedna pozycja dla każdego wiersza faktury.")] IReadOnlyList<PostingLine> Lines,
    [property: JsonPropertyName("pewnosc"), Description("Pewność całej dekretacji, od 0 do 1; poniżej 0,9 albo przy braku informacji dodaj pytanie do księgowej.")] decimal Confidence,
    [property: JsonPropertyName("pytaniaDoKsiegowej"), Description("Pytania do księgowej zamiast zgadywania; pusta lista, gdy wszystko jest jasne.")] IReadOnlyList<string> QuestionsForAccountant);

public enum InvoiceRoute
{
    [JsonStringEnumMemberName("regula")] Rule,
    Agent,
    [JsonStringEnumMemberName("kolejka")] Queue,
}

public enum InvoiceOutcome
{
    [JsonStringEnumMemberName("zaakceptowana")] Accepted,
    [JsonStringEnumMemberName("doKolejki")] Queued,
}

public sealed record RoutingDecision(InvoiceRoute Route, Posting? Posting = null, string? Reason = null);

public sealed record Verdict(InvoiceOutcome Outcome, IReadOnlyList<string> Reasons);
