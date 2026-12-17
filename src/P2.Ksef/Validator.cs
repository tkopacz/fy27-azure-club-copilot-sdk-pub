using System.Globalization;

namespace P2.Ksef;

/// <param name="ModelErrors">Błędy, które model może poprawić (jedna poprawka w tej samej sesji).</param>
/// <param name="DataErrors">Błędy samej faktury (np. niezgodność sum): poprawka modelu ich nie usunie.</param>
public sealed record ValidationResult(IReadOnlyList<string> ModelErrors, IReadOnlyList<string> DataErrors)
{
    public bool IsValid => ModelErrors.Count == 0 && DataErrors.Count == 0;

    public IEnumerable<string> All => DataErrors.Concat(ModelErrors);
}

/// <summary>Pięć reguł z sekcji 4.7 specyfikacji; wszystkie komunikaty mówią modelowi, co poprawić.</summary>
public sealed class Validator(KsefReferenceData data)
{
    public const decimal FixedAssetThreshold = 10000m;
    public const decimal SumTolerance = 0.01m;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public ValidationResult Check(Invoice invoice, Posting posting) =>
        new(ModelErrors(invoice, posting), DataErrors(invoice));

    public IReadOnlyList<string> DataErrors(Invoice invoice)
    {
        var sum = invoice.Lines.Sum(w => w.NetValue);
        return Math.Abs(sum - invoice.NetTotal) > SumTolerance
            ? [$"niezgodność sum na fakturze: suma wartości netto pozycji {Amount(sum)} ≠ P_13_1 {Amount(invoice.NetTotal)}"]
            : [];
    }

    public IReadOnlyList<string> ModelErrors(Invoice invoice, Posting posting)
    {
        var errors = new List<string>();

        if (posting.Confidence is < 0m or > 1m)
            errors.Add($"Pewność {posting.Confidence.ToString(Inv)} poza przedziałem [0; 1]");

        var invoiceLines = invoice.Lines.ToDictionary(w => w.Number);
        foreach (var group in posting.Lines.GroupBy(p => p.LineNumber).Where(g => !invoiceLines.ContainsKey(g.Key)))
            errors.Add($"wiersz {group.Key}: nie istnieje na fakturze (wiersze {invoice.Lines.Min(w => w.Number)}–{invoice.Lines.Max(w => w.Number)})");

        foreach (var line in invoice.Lines)
        {
            var postingLines = posting.Lines.Where(p => p.LineNumber == line.Number).ToList();
            if (postingLines.Count == 0)
            {
                errors.Add($"wiersz {line.Number}: brak pozycji dekretacji (każdy wiersz faktury wymaga dokładnie jednej pozycji)");
                continue;
            }
            if (postingLines.Count > 1)
                errors.Add($"wiersz {line.Number}: więcej niż jedną pozycję dekretacji (wymagana dokładnie jedna)");

            CheckLine(line, postingLines[0], errors);
        }

        return errors;
    }

    private void CheckLine(InvoiceLine line, PostingLine postingLine, List<string> errors)
    {
        var label = $"wiersz {line.Number}";
        var account = data.ChartOfAccounts.Find(postingLine.Account);
        if (account is null)
        {
            errors.Add($"{label}: konto {postingLine.Account} nie istnieje w planie kont (użyj narzędzia plan_kont)");
        }
        else if (!account.Active)
        {
            errors.Add(account.Successor is { } successor
                ? $"{label}: konto {account.Number} jest nieaktywne (wycofane); użyj następcy {successor}"
                : $"{label}: konto {account.Number} jest nieaktywne");
        }

        var mpkProvided = !string.IsNullOrWhiteSpace(postingLine.Mpk);
        if (mpkProvided)
        {
            var mpk = data.Mpk.Find(postingLine.Mpk);
            if (mpk is null) errors.Add($"{label}: MPK {postingLine.Mpk} nie istnieje (użyj narzędzia mpk)");
            else if (!mpk.Active) errors.Add($"{label}: MPK {mpk.Code} jest nieaktywne");
        }
        else if (account is { MpkRequired: true })
        {
            errors.Add($"{label}: MPK wymagane dla konta {account.Number}");
        }

        if (postingLine.NetAmount != line.NetValue)
            errors.Add($"{label}: KwotaNetto {Amount(postingLine.NetAmount)} różni się od P_11 {Amount(line.NetValue)}");

        // Próg środka trwałego dotyczy sprzętu (towarów), nie usług: usługa za 15 000 zł to nadal koszt.
        if (account is not null)
        {
            var goods = !string.Equals(line.Unit, "usł.", StringComparison.OrdinalIgnoreCase);
            if (account.Number.StartsWith('4') && goods && line.UnitNetPrice > FixedAssetThreshold)
                errors.Add($"{label}: cena jednostkowa {Amount(line.UnitNetPrice)} zł netto przekracza {FixedAssetThreshold:0} zł — sprzęt należy ująć jako środek trwały (010-04), nie na koncie kosztowym {account.Number}");
            else if (account.Number.StartsWith("010-", StringComparison.Ordinal) && line.UnitNetPrice <= FixedAssetThreshold)
                errors.Add($"{label}: cena jednostkowa {Amount(line.UnitNetPrice)} zł netto nie przekracza {FixedAssetThreshold:0} zł — to nie środek trwały (konto {account.Number}); użyj konta kosztowego, np. 401-03 dla wyposażenia niskocennego");
        }
    }

    private static string Amount(decimal amount) => amount.ToString("0.00", Inv);
}
