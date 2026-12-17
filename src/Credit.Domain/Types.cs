using System.Text.Json.Serialization;

namespace AzureClub.Credit.Domain;

/// <summary>Rodzaje dochodów rozpoznawane przez scoring (wartości argumentu <c>rodzaj</c> narzędzia <c>credit_score</c>).</summary>
public static class IncomeKind
{
    public const string EmploymentContract = "umowa_o_prace";
    public const string Business = "dzialalnosc";

    public static readonly IReadOnlyList<string> All = [EmploymentContract, Business];
}

/// <summary>Rodzaje zobowiązań rozpoznawane przez scoring.</summary>
public static class LiabilityKind
{
    public const string LoanInstallment = "rata_kredytu";
    public const string LeaseInstallment = "rata_leasingu";
    public const string CreditCard = "karta_kredytowa";

    public static readonly IReadOnlyList<string> All = [LoanInstallment, LeaseInstallment, CreditCard];
}

/// <summary>Dokument wniosku (metadane z <c>wniosek.json</c>).</summary>
public sealed record ApplicationDocument(string Id, [property: JsonPropertyName("plik")] string File, [property: JsonPropertyName("nazwa")] string Name, [property: JsonPropertyName("liczbaStron")] int PageCount);

/// <summary>Wniosek kredytowy; <see cref="InterestRate"/> w procentach rocznych (7,2 = 7,2%).</summary>
public sealed record LoanApplication(
    string Id,
    [property: JsonPropertyName("klient")] string Customer,
    [property: JsonPropertyName("cel")] string Purpose,
    [property: JsonPropertyName("kwota")] decimal Amount,
    [property: JsonPropertyName("okresMies")] int TermMonths,
    [property: JsonPropertyName("oprocentowanie")] decimal InterestRate,
    [property: JsonPropertyName("rodzajOprocentowania")] string InterestRateType,
    [property: JsonPropertyName("dataWniosku")] DateOnly ApplicationDate,
    [property: JsonPropertyName("dokumenty")] IReadOnlyList<ApplicationDocument> Documents);

/// <summary>Miejsce w dokumencie: identyfikator dokumentu (D1…D5), numer strony (od 1) i dosłowny cytat z tej strony.</summary>
public sealed record Source(string DocId, [property: JsonPropertyName("strona")] int Page, [property: JsonPropertyName("cytat")] string Quote);

/// <summary>Fakt z dokumentu wniosku; <see cref="Amount"/> jest kwotą z cytatu (null dla faktów bez kwoty, np. daty).</summary>
public sealed record Fact([property: JsonPropertyName("rodzaj")] string Kind, [property: JsonPropertyName("opis")] string Description, [property: JsonPropertyName("kwota")] decimal? Amount, [property: JsonPropertyName("zrodlo")] Source Source);

/// <summary>
/// Pozycja dochodu przekazywana do scoringu. <see cref="Share"/> (0–1) to decyzja analityka dla dochodu z działalności
/// (np. 0,5 = „uwzględnić 50%”, 0 = „nie uwzględniać”), a dla umowy o pracę 1; udział z polityki (70% przychodu z działalności) dolicza kod.
/// <see cref="FactSource"/>: „D2:2” (dokument:strona faktu) albo „BIK”.
/// </summary>
public sealed record IncomeInput([property: JsonPropertyName("rodzaj")] string Kind, [property: JsonPropertyName("kwota")] decimal Amount, [property: JsonPropertyName("udzial")] decimal Share, [property: JsonPropertyName("zrodloFaktu")] string FactSource);

/// <summary>Pozycja zobowiązania: rata (<see cref="Amount"/>) albo karta kredytowa (<see cref="Limit"/>; obciążenie liczy kod z polityki).</summary>
public sealed record LiabilityInput([property: JsonPropertyName("rodzaj")] string Kind, [property: JsonPropertyName("kwota")] decimal? Amount, decimal? Limit, [property: JsonPropertyName("zrodloFaktu")] string FactSource);

public sealed record ScoringInput(
    [property: JsonPropertyName("wniosekId")] string ApplicationId,
    [property: JsonPropertyName("dochody")] IReadOnlyList<IncomeInput> Incomes,
    [property: JsonPropertyName("zobowiazania")] IReadOnlyList<LiabilityInput> Liabilities,
    [property: JsonPropertyName("kwota")] decimal Amount,
    [property: JsonPropertyName("okresMies")] int TermMonths,
    [property: JsonPropertyName("oprocentowanie")] decimal InterestRate);

/// <summary>
/// Wynik scoringu (wszystko liczy kod). <see cref="Liabilities"/> to łączne miesięczne obciążenie razem z ratą nowego kredytu;
/// <see cref="Dti"/> i <see cref="DtiLimit"/> w punktach procentowych (51,4 = 51,4%), <see cref="Dti"/> zaokrąglone do 0,1 pp;
/// <see cref="MaxInstallment"/> to największa rata nowego kredytu mieszcząca się w limicie DTI (przy istniejących zobowiązaniach i dochodzie), a
/// <see cref="MaxAmount"/> — kwota kredytu o takiej racie (przy okresie i oprocentowaniu wniosku).
/// </summary>
public sealed record ScoringResult(
    [property: JsonPropertyName("kwota")] decimal Amount,
    [property: JsonPropertyName("rata")] decimal Installment,
    [property: JsonPropertyName("dochod")] decimal Income,
    [property: JsonPropertyName("zobowiazania")] decimal Liabilities,
    decimal Dti,
    [property: JsonPropertyName("limitDti")] decimal DtiLimit,
    [property: JsonPropertyName("wPolityce")] bool WithinPolicy,
    [property: JsonPropertyName("maksRata")] decimal MaxInstallment,
    [property: JsonPropertyName("maksKwota")] decimal MaxAmount);

/// <summary>Rekomendacja przygotowana dla analityka; <see cref="DecisionBelongsTo"/> zawsze „analityk”.</summary>
public sealed record Recommendation(
    [property: JsonPropertyName("wniosekId")] string ApplicationId,
    [property: JsonPropertyName("fakty")] IReadOnlyList<Fact> Facts,
    [property: JsonPropertyName("scoringWnioskowany")] ScoringResult RequestedScoring,
    [property: JsonPropertyName("scoringAlternatywny")] ScoringResult? AlternativeScoring,
    [property: JsonPropertyName("niezgodnosciZPolityka")] IReadOnlyList<string> PolicyViolations,
    [property: JsonPropertyName("pytaniaIDecyzjeAnalityka")] IReadOnlyList<string> AnalystQuestionsAndDecisions,
    [property: JsonPropertyName("propozycja")] string Proposal,
    [property: JsonPropertyName("uzasadnienie")] string Justification,
    [property: JsonPropertyName("decyzjaNalezyDo")] string DecisionBelongsTo);
