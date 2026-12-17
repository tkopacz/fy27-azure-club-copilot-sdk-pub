using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using AzureClub.Credit.Domain;
using AzureClub.Shared;

namespace AzureClub.Credit.Agent;

/// <summary>Wywołanie <c>credit_score</c> z sesji: argumenty i wynik (null, gdy narzędzie zwróciło błąd walidacji).</summary>
public sealed record ScoringCall(ScoringInput Input, ScoringResult? Result);

/// <summary>Odczyt zapisów <see cref="ToolCallRecorder"/> dla narzędzi Credit.Agent.</summary>
public static class SessionCalls
{
    public const string CreditScore = "credit_score";
    public const string BikReport = "bik_report";

    public static IReadOnlyList<ScoringCall> Scoring(ToolCallRecorder registry)
    {
        var result = new List<ScoringCall>();
        foreach (var call in registry.ForTool(CreditScore))
        {
            var input = JsonSerializer.Deserialize<ScoringInput>(call.Arguments, Json.Options);
            if (input is null) continue;
            result.Add(new ScoringCall(input, ReadResult(call.Result)));
        }
        return result;
    }

    /// <summary>Pozycje z raportów BIK zwróconych w tej sesji (puste, gdy <c>bik_report</c> nie został wykonany).</summary>
    public static IReadOnlyList<BikEntry> BikEntries(ToolCallRecorder registry) =>
        registry.ForTool(BikReport)
            .Where(w => w.Result is { ValueKind: JsonValueKind.Array })
            .SelectMany(w => w.Result!.Value.Deserialize<List<BikEntry>>(Json.Options) ?? [])
            .ToList();

    private static ScoringResult? ReadResult(JsonElement? result)
    {
        if (result is not { ValueKind: JsonValueKind.Object } obj || obj.TryGetProperty("blad", out _)) return null;
        return obj.Deserialize<ScoringResult>(Json.Options);
    }
}

/// <summary>
/// Walidator wyniku agenta (3.9): cytaty występują na wskazanych stronach, liczby scoringu równe wynikom <c>credit_score</c> z sesji,
/// kwoty scoringu pochodzą z faktów z cytatami (albo z raportu BIK z sesji), decyzja należy do analityka.
/// </summary>
public sealed partial class Validator(Documents documents, CreditPolicy? policy = null)
{
    private readonly CreditPolicy _policy = policy ?? CreditPolicy.Default;

    public const string Analyst = "analityk";

    /// <summary>Cytat każdego źródła występuje na wskazanej stronie dokumentu tego wniosku (po normalizacji białych znaków, NBSP i wielkości liter).</summary>
    public IReadOnlyList<string> CheckQuotes(string applicationId, IEnumerable<Source> sources)
    {
        var errors = new List<string>();
        foreach (var source in sources)
            errors.AddRange(CheckSource(applicationId, source, null, null));
        return errors;
    }

    public IReadOnlyList<string> Check(Recommendation recommendation, string applicationId, ToolCallRecorder registry)
    {
        var errors = new List<string>();
        if (recommendation.ApplicationId != applicationId)
            errors.Add($"WniosekId „{recommendation.ApplicationId}” różni się od oceny wniosku {applicationId}.");
        if (recommendation.Facts.Count == 0)
            errors.Add("Rekomendacja nie zawiera faktów z cytatami.");
        foreach (var fact in recommendation.Facts)
            errors.AddRange(CheckSource(applicationId, fact.Source, fact.Description, fact.Amount));

        if (!string.Equals(QuoteText.Normalize(recommendation.DecisionBelongsTo), Analyst, StringComparison.Ordinal))
            errors.Add($"DecyzjaNalezyDo musi mieć wartość „{Analyst}” (decyzję podejmuje analityk).");
        if (string.IsNullOrWhiteSpace(recommendation.Proposal) || string.IsNullOrWhiteSpace(recommendation.Justification))
            errors.Add("Propozycja i Uzasadnienie nie mogą być puste.");

        errors.AddRange(CheckScoring(recommendation, applicationId, registry));
        return errors;
    }

    public IReadOnlyList<string> Check(AnalysisResult analysis, string applicationId)
    {
        var errors = new List<string>();
        if (analysis.ApplicationId != applicationId)
            errors.Add($"WniosekId „{analysis.ApplicationId}” różni się od analizowanego wniosku {applicationId}.");
        if (analysis.Facts.Count == 0)
            errors.Add("Analiza nie zawiera faktów z cytatami.");

        foreach (var fact in analysis.Facts)
            errors.AddRange(CheckSource(applicationId, fact.Source, fact.Description, fact.Amount));

        foreach (var income in analysis.Incomes)
        {
            if (!IncomeKind.All.Contains(income.Kind))
                errors.Add($"Dochód „{income.Description}”: nieznany rodzaj „{income.Kind}” (dozwolone: {string.Join(", ", IncomeKind.All)}).");
            errors.AddRange(CheckSource(applicationId, income.Source, income.Description, income.Amount));
        }

        foreach (var liability in analysis.Liabilities)
        {
            if (!LiabilityKind.All.Contains(liability.Kind))
                errors.Add($"Zobowiązanie „{liability.Description}”: nieznany rodzaj „{liability.Kind}” (dozwolone: {string.Join(", ", LiabilityKind.All)}).");
            var liabilityAmount = liability.Kind == LiabilityKind.CreditCard ? liability.Limit : liability.Amount;
            if (liabilityAmount is null)
                errors.Add($"Zobowiązanie „{liability.Description}”: brak {(liability.Kind == LiabilityKind.CreditCard ? "limitu karty" : "kwoty raty")}.");
            errors.AddRange(CheckSource(applicationId, liability.Source, liability.Description, liabilityAmount));
        }

        foreach (var question in analysis.OpenQuestions)
        {
            if (QuestionCodes.Get(question.Code) is null)
                errors.Add($"Pytanie otwarte ma nieznany kod „{question.Code}” (dozwolone: {string.Join(", ", QuestionCodes.All)}).");
        }

        errors.AddRange(CheckBusiness(analysis, applicationId));
        return errors;
    }

    private IEnumerable<string> CheckBusiness(AnalysisResult analysis, string applicationId)
    {
        var hasBusiness = analysis.Incomes.Any(d => d.Kind == IncomeKind.Business);
        var dateFact = analysis.Facts.FirstOrDefault(f => f.Kind == FactKind.BusinessStartDate);
        if (hasBusiness && dateFact is null)
        {
            yield return $"Dochód z działalności wymaga faktu „{FactKind.BusinessStartDate}” (data rozpoczęcia z CEIDG) z cytatem.";
            yield break;
        }
        if (dateFact is null) yield break;

        var date = DateFromQuote(dateFact.Source.Quote);
        if (date is null)
        {
            yield return $"Fakt „{FactKind.BusinessStartDate}”: cytat nie zawiera daty w formacie d.M.rrrr.";
            yield break;
        }

        var applicationDate = documents.Application(applicationId).ApplicationDate;
        var months = (applicationDate.Year - date.Value.Year) * 12 + applicationDate.Month - date.Value.Month - (applicationDate.Day < date.Value.Day ? 1 : 0);
        if (months < _policy.MinBusinessMonths && !analysis.OpenQuestions.Any(p => p.Code == QuestionCodes.BusinessUnder12M))
            yield return $"Działalność trwa {months} mies. (<{_policy.MinBusinessMonths}); wymagane pytanie otwarte „{QuestionCodes.BusinessUnder12M}”.";
    }

    private IEnumerable<string> CheckSource(string applicationId, Source source, string? description, decimal? amount)
    {
        var label = description is null ? $"Źródło {source.DocId} str. {source.Page}" : $"„{description}” ({source.DocId} str. {source.Page})";

        if (!documents.TryPage(applicationId, source.DocId, source.Page, out var page, out var error))
        {
            yield return $"{label}: {error}";
            yield break;
        }

        if (!QuoteText.Contains(page!.Text, source.Quote))
        {
            yield return $"{label}: cytat „{source.Quote}” nie występuje na tej stronie dokumentu.";
            yield break;
        }

        if (amount is { } value)
        {
            if (!AmountsInQuote(source.Quote).Contains(value))
                yield return $"{label}: kwota {value.ToString("0.00", CultureInfo.InvariantCulture)} nie występuje w cytacie (kwota musi pochodzić z cytatu, bez przeliczeń).";
            else if (!AmountsInQuote(page.Text).Contains(value))
                yield return $"{label}: cytat zaczyna się lub kończy w środku liczby — kwota {value.ToString("0.00", CultureInfo.InvariantCulture)} nie występuje na stronie jako osobna liczba; cytuj całą liczbę.";
        }
    }

    private IEnumerable<string> CheckScoring(Recommendation recommendation, string applicationId, ToolCallRecorder registry)
    {
        var requested = recommendation.RequestedScoring;
        var calls = SessionCalls.Scoring(registry);
        var applicationAmount = documents.Application(applicationId).Amount;
        var bikEntries = SessionCalls.BikEntries(registry);
        var errors = new List<string>();

        if (requested.Amount != applicationAmount)
            errors.Add($"ScoringWnioskowany.Kwota ({requested.Amount.ToString("0.00", CultureInfo.InvariantCulture)}) musi być kwotą wniosku ({applicationAmount.ToString("0.00", CultureInfo.InvariantCulture)}).");
        if (recommendation.AlternativeScoring?.Amount == applicationAmount)
            errors.Add("ScoringAlternatywny dotyczy kwoty wniosku; kwota alternatywna musi być inna.");

        ScoringCall? Find(decimal amount, string label)
        {
            // ostatnie udane wywołanie z tą kwotą: po uzupełnieniu BIK liczy się nowy scoring, nie wstępny
            var call = calls.LastOrDefault(w => w.Result is not null && w.Result.Amount == amount);
            if (call is null)
                errors.Add($"{label}: w tej sesji nie wykonano credit_score dla kwoty {amount.ToString("0.00", CultureInfo.InvariantCulture)}; liczby muszą pochodzić z narzędzia.");
            return call;
        }

        var requestedCall = Find(requested.Amount, "ScoringWnioskowany");
        if (requestedCall is not null)
        {
            errors.AddRange(Differences("ScoringWnioskowany", requested, requestedCall.Result!));
        }

        var alternative = recommendation.AlternativeScoring;
        ScoringCall? alternativeCall = null;
        if (alternative is not null)
        {
            alternativeCall = Find(alternative.Amount, "ScoringAlternatywny");
            if (alternativeCall is not null)
                errors.AddRange(Differences("ScoringAlternatywny", alternative, alternativeCall.Result!));
        }

        foreach (var (label, call) in new[] { ("ScoringWnioskowany", requestedCall), ("ScoringAlternatywny", alternativeCall) })
        {
            if (call is not null)
                errors.AddRange(CheckArguments(label, call.Input, recommendation.Facts, bikEntries));
        }

        return errors;
    }

    private static IEnumerable<string> CheckArguments(string label, ScoringInput input, IReadOnlyList<Fact> facts, IReadOnlyList<BikEntry> bikEntries)
    {
        foreach (var income in input.Incomes)
        {
            if (!CheckFactSource(income.FactSource, income.Amount, facts, bikEntries, out var error))
                yield return $"{label}: dochód „{income.Kind}” {income.Amount.ToString("0.00", CultureInfo.InvariantCulture)}: {error}";
        }

        foreach (var liability in input.Liabilities)
        {
            var amount = liability.Kind == LiabilityKind.CreditCard ? liability.Limit : liability.Amount;
            if (amount is null) continue;
            if (!CheckFactSource(liability.FactSource, amount.Value, facts, bikEntries, out var error))
                yield return $"{label}: zobowiązanie „{liability.Kind}” {amount.Value.ToString("0.00", CultureInfo.InvariantCulture)}: {error}";
        }
    }

    internal static bool CheckFactSource(string factSource, decimal amount, IReadOnlyList<Fact> facts, IReadOnlyList<BikEntry> bikEntries, out string error)
    {
        error = "";
        if (string.Equals(factSource, BikFactSource, StringComparison.OrdinalIgnoreCase))
        {
            if (bikEntries.Any(p => p.Installment == amount || p.Limit == amount)) return true;
            error = "brak takiej pozycji w raporcie bik_report z tej sesji.";
            return false;
        }

        var match = DocumentFactSource().Match(factSource);
        if (!match.Success)
        {
            error = $"zrodloFaktu „{factSource}” ma niepoprawny format (oczekiwano „D2:2” albo „BIK”).";
            return false;
        }

        var docId = match.Groups["doc"].Value;
        var page = int.Parse(match.Groups["strona"].Value, CultureInfo.InvariantCulture);
        if (facts.Any(f => string.Equals(f.Source.DocId, docId, StringComparison.OrdinalIgnoreCase) && f.Source.Page == page && f.Amount == amount))
            return true;

        error = $"w rekomendacji nie ma faktu z cytatem {docId} str. {page} o tej kwocie.";
        return false;
    }

    public const string BikFactSource = "BIK";

    private static IEnumerable<string> Differences(string label, ScoringResult recommendation, ScoringResult fromTool)
    {
        (string Name, decimal A, decimal B)[] fields =
        [
            ("Kwota", recommendation.Amount, fromTool.Amount),
            ("Rata", recommendation.Installment, fromTool.Installment),
            ("Dochod", recommendation.Income, fromTool.Income),
            ("Zobowiazania", recommendation.Liabilities, fromTool.Liabilities),
            ("Dti", recommendation.Dti, fromTool.Dti),
            ("LimitDti", recommendation.DtiLimit, fromTool.DtiLimit),
            ("MaksRata", recommendation.MaxInstallment, fromTool.MaxInstallment),
            ("MaksKwota", recommendation.MaxAmount, fromTool.MaxAmount),
        ];
        foreach (var (name, a, b) in fields)
        {
            if (a != b)
                yield return $"{label}.{name} = {a.ToString(CultureInfo.InvariantCulture)} różni się od wyniku credit_score ({b.ToString(CultureInfo.InvariantCulture)}); przepisz wynik narzędzia bez zmian.";
        }
        if (recommendation.WithinPolicy != fromTool.WithinPolicy)
            yield return $"{label}.WPolityce = {recommendation.WithinPolicy} różni się od wyniku credit_score ({fromTool.WithinPolicy}).";
    }

    /// <summary>Liczby z tekstu w zapisie polskim („8 240,15 zł”, „560 000 zł”) jako <see cref="decimal"/>.</summary>
    internal static IReadOnlyCollection<decimal> AmountsInQuote(string quote)
    {
        var result = new HashSet<decimal>();
        foreach (Match m in NumberInText().Matches(QuoteText.Normalize(quote)))
        {
            var text = m.Value.Replace(" ", "", StringComparison.Ordinal).Replace(',', '.');
            if (decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var value))
                result.Add(value);
        }
        return result;
    }

    internal static DateOnly? DateFromQuote(string quote)
    {
        var m = PolishDate().Match(quote);
        return m.Success
            && DateOnly.TryParseExact($"{m.Groups["d"].Value}.{m.Groups["m"].Value}.{m.Groups["r"].Value}", "d.M.yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : null;
    }

    [GeneratedRegex(@"^(?<doc>D\d+):(?<strona>\d+)$", RegexOptions.IgnoreCase)]
    private static partial Regex DocumentFactSource();

    // grupy tysięcy rozdzielone pojedynczą spacją (po normalizacji NBSP), część dziesiętna po przecinku
    [GeneratedRegex(@"\d{1,3}(?: \d{3})+(?:,\d{1,2})?|\d+(?:,\d{1,2})?")]
    private static partial Regex NumberInText();

    [GeneratedRegex(@"(?<d>\d{1,2})\.(?<m>\d{1,2})\.(?<r>\d{4})")]
    private static partial Regex PolishDate();
}

/// <summary>Walidatory dla tur typowanych (<c>TuraAsync&lt;T&gt;</c>) — dla własnych typów wyniku z cytatami (np. odczyt operatu w przykładzie 5).</summary>
public static class Validators
{
    public static Func<T, IReadOnlyList<string>> QuoteOnPage<T>(Documents documents, string applicationId, Func<T, IEnumerable<Source>> sources)
    {
        var validator = new Validator(documents);
        return result => validator.CheckQuotes(applicationId, sources(result));
    }
}
