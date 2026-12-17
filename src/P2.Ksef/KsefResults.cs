using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using AzureClub.Shared;

namespace P2.Ksef;

public sealed record RunSummary(
    int Invoices,
    int Rule,
    int Agent,
    int Queue,
    int BulkAccepted,
    int ToAccountantQueue,
    long SessionsCreated,
    long SessionsClosed,
    long SessionsOpen,
    long SessionsAborted,
    TimeSpan Duration,
    long InputTokens,
    long OutputTokens,
    double Cost,
    double AiCredits)
{
    public static RunSummary From(IReadOnlyList<KsefInvoiceResult> results, SessionCounters sessions, TimeSpan duration)
    {
        var usage = results.Select(w => w.Usage).OfType<SessionUsage>().ToList();
        return new RunSummary(
            results.Count,
            results.Count(w => w.Route == InvoiceRoute.Rule),
            results.Count(w => w.Route == InvoiceRoute.Agent),
            results.Count(w => w.Route == InvoiceRoute.Queue),
            results.Count(w => w.Outcome == InvoiceOutcome.Accepted),
            results.Count(w => w.Outcome == InvoiceOutcome.Queued),
            sessions.Created, sessions.Closed, sessions.Open, sessions.Aborted,
            duration,
            usage.Sum(z => z.InputTokens), usage.Sum(z => z.OutputTokens),
            usage.Sum(z => z.Cost), usage.Sum(z => z.AiCredits));
    }

    public IReadOnlyList<(string Name, string Value)> Rows() =>
    [
        ("Faktury w skrzynce", Invoices.ToString(CultureInfo.InvariantCulture)),
        ("Ścieżka: reguła (bez modelu)", Rule.ToString(CultureInfo.InvariantCulture)),
        ("Ścieżka: agent", Agent.ToString(CultureInfo.InvariantCulture)),
        ("Ścieżka: kolejka księgowej (bez modelu)", Queue.ToString(CultureInfo.InvariantCulture)),
        ("Akceptacja zbiorcza", BulkAccepted.ToString(CultureInfo.InvariantCulture)),
        ("Do kolejki księgowej (łącznie)", ToAccountantQueue.ToString(CultureInfo.InvariantCulture)),
        ("Sesje: utworzone / zamknięte / otwarte", $"{SessionsCreated} / {SessionsClosed} / {SessionsOpen}"),
        ("Sesje: tury przerwane (AbortAsync)", SessionsAborted.ToString(CultureInfo.InvariantCulture)),
        ("Czas przebiegu", Duration.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s"),
        ("Tokeny wejściowe / wyjściowe", $"{InputTokens} / {OutputTokens}"),
        ("Koszt (mnożnik rozliczeniowy modelu)", Cost.ToString("0.00", CultureInfo.InvariantCulture)),
        ("Koszt (AI Credits)", AiCredits.ToString("0.0000", CultureInfo.InvariantCulture)),
    ];
}

/// <summary>Wyniki przebiegu: <c>dekretacje.jsonl</c> (linia na fakturę) i <c>raport.md</c>.</summary>
public static class KsefResults
{
    private sealed record JsonlLine(
        [property: JsonPropertyName("numer")] string Number,
        [property: JsonPropertyName("sprzedawca")] Party Seller,
        [property: JsonPropertyName("sciezka")] InvoiceRoute Route,
        [property: JsonPropertyName("wynik")] InvoiceOutcome Outcome,
        [property: JsonPropertyName("powody")] IReadOnlyList<string> Reasons,
        [property: JsonPropertyName("pewnosc")] decimal? Confidence,
        [property: JsonPropertyName("poprawki")] int Corrections,
        [property: JsonPropertyName("statusTury")] TurnStatus? TurnStatus,
        [property: JsonPropertyName("czasMs")] long DurationMs,
        [property: JsonPropertyName("sesjaId")] string? SessionId,
        [property: JsonPropertyName("zuzycie")] SessionUsage? Usage,
        [property: JsonPropertyName("dekretacja")] Posting? Posting);

    public static string Line(KsefInvoiceResult w) => Json.Serialize(new JsonlLine(
        w.Invoice.Number,
        w.Invoice.Seller,
        w.Route,
        w.Outcome,
        w.Reasons,
        w.Posting?.Confidence,
        w.Corrections,
        w.TurnStatus,
        (long)w.Duration.TotalMilliseconds,
        w.SessionId,
        w.Usage,
        w.Posting));

    public static async Task SaveAsync(string directory, IReadOnlyList<KsefInvoiceResult> results, RunSummary summary, CancellationToken ct = default)
    {
        Directory.CreateDirectory(directory);
        await File.WriteAllLinesAsync(Path.Combine(directory, "dekretacje.jsonl"), results.Select(Line), new UTF8Encoding(false), ct);
        await File.WriteAllTextAsync(Path.Combine(directory, "raport.md"), Report(results, summary), new UTF8Encoding(false), ct);
    }

    public static string Report(IReadOnlyList<KsefInvoiceResult> results, RunSummary summary)
    {
        var text = new StringBuilder();
        text.AppendLine("# Raport dekretacji faktur z KSeF").AppendLine();
        text.AppendLine("## Podsumowanie").AppendLine();
        text.AppendLine("| Miara | Wartość |").AppendLine("|---|---|");
        foreach (var (name, value) in summary.Rows())
            text.AppendLine(CultureInfo.InvariantCulture, $"| {name} | {value} |");

        text.AppendLine().AppendLine("## Faktury").AppendLine();
        text.AppendLine("| Numer | Sprzedawca | Ścieżka | Wynik | Pewność | Konta | Poprawki | Czas [s] |").AppendLine("|---|---|---|---|---|---|---|---|");
        foreach (var w in results)
        {
            var accounts = w.Posting is null ? "—" : string.Join(", ", w.Posting.Lines.Select(p => $"{p.Account}/{p.Mpk}"));
            var confidence = w.Posting is null ? "—" : w.Posting.Confidence.ToString("0.00", CultureInfo.InvariantCulture);
            text.AppendLine(CultureInfo.InvariantCulture,
                $"| {w.Invoice.Number} | {Cell(w.Invoice.Seller.Name)} | {Route(w.Route)} | {Outcome(w.Outcome)} | {confidence} | {accounts} | {w.Corrections} | {w.Duration.TotalSeconds:0.0} |");
        }

        var queue = results.Where(w => w.Outcome == InvoiceOutcome.Queued).ToList();
        text.AppendLine().AppendLine("## Kolejka księgowej").AppendLine();
        if (queue.Count == 0) text.AppendLine("Brak faktur w kolejce.");
        foreach (var w in queue)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"- **{w.Invoice.Number}** ({Cell(w.Invoice.Seller.Name)}):");
            foreach (var reason in w.Reasons) text.AppendLine(CultureInfo.InvariantCulture, $"  - {Cell(reason)}");
        }
        return text.ToString();
    }

    public static string Route(InvoiceRoute route) => route switch
    {
        InvoiceRoute.Rule => "reguła",
        InvoiceRoute.Agent => "agent",
        _ => "kolejka",
    };

    public static string Outcome(InvoiceOutcome outcome) => outcome == InvoiceOutcome.Accepted ? "akceptacja zbiorcza" : "kolejka księgowej";

    private static string Cell(string text) => text.Replace("|", "\\|", StringComparison.Ordinal).Replace('\n', ' ');
}
