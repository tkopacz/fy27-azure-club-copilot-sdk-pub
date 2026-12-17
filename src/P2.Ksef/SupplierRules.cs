namespace P2.Ksef;

/// <summary>Reguły w kodzie: co obsłuży reguła dostawcy, co kolejka księgowej, a co dopiero agent.</summary>
public static class SupplierRules
{
    public const string RuleSource = "polityka:regula-dostawcy";

    public static RoutingDecision Decide(Invoice invoice, Suppliers suppliers)
    {
        // Kontrola waluty ma pierwszeństwo: reguły dostawców dotyczą tylko faktur w PLN.
        if (!string.Equals(invoice.Currency, "PLN", StringComparison.OrdinalIgnoreCase))
            return new RoutingDecision(InvoiceRoute.Queue, Reason: $"waluta {invoice.Currency} inna niż PLN");

        var rule = suppliers.Find(invoice.Seller.Nip) is { Known: true, Rule: { } r } ? r : null;
        if (rule is null) return new RoutingDecision(InvoiceRoute.Agent);

        var lines = new List<PostingLine>(invoice.Lines.Count);
        foreach (var line in invoice.Lines)
        {
            var name = Phrase.Normalize(line.Name);
            var keyword = rule.Keywords.FirstOrDefault(s => name.Contains(Phrase.Normalize(s), StringComparison.Ordinal));
            if (keyword is null) return new RoutingDecision(InvoiceRoute.Agent);

            lines.Add(new PostingLine(line.Number, rule.Account, rule.Mpk, rule.Category, line.NetValue,
                $"Reguła dostawcy {invoice.Seller.Name}: pozycja zawiera frazę „{keyword}”.", [RuleSource]));
        }

        return new RoutingDecision(InvoiceRoute.Rule, new Posting(invoice.Number, lines, 1m, []));
    }
}

public static class Routing
{
    public const decimal ConfidenceThreshold = 0.9m;

    /// <summary>Akceptacja zbiorcza tylko przy poprawnej walidacji i pewności ≥ progu; inaczej kolejka księgowej z powodami.</summary>
    public static Verdict Resolve(Posting posting, ValidationResult validation, decimal threshold = ConfidenceThreshold)
    {
        var reasons = new List<string>(validation.All);
        if (posting.Confidence < threshold)
            reasons.Add(FormattableString.Invariant($"pewność {posting.Confidence:0.00} poniżej progu {threshold:0.00}"));

        if (reasons.Count == 0) return new Verdict(InvoiceOutcome.Accepted, []);

        reasons.AddRange(posting.QuestionsForAccountant.Select(p => "pytanie do księgowej: " + p));
        return new Verdict(InvoiceOutcome.Queued, reasons);
    }
}
