using System.Text.Json.Serialization;
using AzureClub.Credit.Agent;
using AzureClub.Credit.Domain;

namespace AzureClub.P5.CreditProcess;

/// <summary>Wejście procesu: wniosek z dokumentami oraz zgoda klienta na zapytanie do BIK (rejestrowana przez krok przyjęcia).</summary>
public sealed record ApplicationReceived(
    [property: JsonPropertyName("wniosekId")] string ApplicationId,
    [property: JsonPropertyName("zgodaBik")] bool BikConsent);

public sealed record ApplicationComplete([property: JsonPropertyName("wniosekId")] string ApplicationId);

/// <summary>Odczyt z operatu (D5): wartość rynkowa z cytatem; LTV liczy kod.</summary>
public sealed record AppraisalReading(
    [property: JsonPropertyName("wartoscRynkowa")] decimal MarketValue,
    [property: JsonPropertyName("zrodlo")] Source Source);

/// <summary>Wspólny typ wyniku trzech gałęzi równoległych (fan-in przyjmuje tablicę jednego typu); wypełniona jest dokładnie jedna sekcja.</summary>
public sealed record BranchResult(
    [property: JsonPropertyName("wniosekId")] string ApplicationId,
    [property: JsonPropertyName("krok")] string Step,
    [property: JsonPropertyName("analiza")] AnalysisResult? Analysis,
    [property: JsonPropertyName("operat")] AppraisalReading? Appraisal,
    [property: JsonPropertyName("bik")] IReadOnlyList<BikEntry>? Bik);

/// <summary>Ocena kredytowa: wszystko, co policzył kod (scoring, LTV), oraz kwota, której dotyczy ocena.</summary>
public sealed record CreditAssessment(
    [property: JsonPropertyName("wniosekId")] string ApplicationId,
    [property: JsonPropertyName("scoring")] ScoringResult Scoring,
    [property: JsonPropertyName("wartoscNieruchomosci")] decimal PropertyValue,
    [property: JsonPropertyName("ltv")] decimal Ltv,
    [property: JsonPropertyName("kwotaWnioskowana")] decimal RequestedAmount)
{
    public bool AnalystDecides(CreditPolicy policy) => Scoring.WithinPolicy && Scoring.Amount <= policy.AnalystDecisionLimit;
}

public enum DecisionKind
{
    [JsonStringEnumMemberName("tak")] Yes,
    [JsonStringEnumMemberName("takInnaKwota")] YesDifferentAmount,
    [JsonStringEnumMemberName("nie")] No,
}

/// <summary>Dotychczasowe (polskie) nazwy rodzajów decyzji wpisywane do historii i dokumentów.</summary>
public static class DecisionKindNames
{
    public static string Of(DecisionKind kind) => kind switch
    {
        DecisionKind.Yes => "Tak",
        DecisionKind.YesDifferentAmount => "TakInnaKwota",
        DecisionKind.No => "Nie",
        _ => kind.ToString(),
    };
}

/// <summary>Decyzja człowieka (analityka lub komitetu) zapisywana z autorem, czasem i uzasadnieniem.</summary>
public sealed record Decision(
    [property: JsonPropertyName("wniosekId")] string ApplicationId,
    [property: JsonPropertyName("rodzaj")] DecisionKind Kind,
    [property: JsonPropertyName("kwota")] decimal? Amount,
    [property: JsonPropertyName("autor")] string Author,
    [property: JsonPropertyName("uzasadnienie")] string Justification,
    [property: JsonPropertyName("czas")] DateTimeOffset? Time = null);

/// <summary>Stan po decyzji: decyzja i ocena obowiązująca po niej (po „innej kwocie” — z ponownego scoringu).</summary>
public sealed record Resolution(
    [property: JsonPropertyName("wniosekId")] string ApplicationId,
    [property: JsonPropertyName("decyzja")] Decision Decision,
    [property: JsonPropertyName("ocena")] CreditAssessment Assessment,
    [property: JsonPropertyName("organ")] string Authority);

/// <summary>Dokument do akceptacji: projekt umowy albo pismo odmowne.</summary>
public sealed record Document(
    [property: JsonPropertyName("wniosekId")] string ApplicationId,
    [property: JsonPropertyName("rodzaj")] string Kind,
    [property: JsonPropertyName("tresc")] string Content);

public sealed record Acceptance(
    [property: JsonPropertyName("wniosekId")] string ApplicationId,
    [property: JsonPropertyName("zaakceptowano")] bool Accepted,
    [property: JsonPropertyName("autor")] string Author,
    [property: JsonPropertyName("uwagi")] string? Notes = null);

public sealed record ProcessResult(
    [property: JsonPropertyName("wniosekId")] string ApplicationId,
    [property: JsonPropertyName("rezultat")] string Outcome,
    [property: JsonPropertyName("kwotaPrzyznana")] string? GrantedAmount,
    [property: JsonPropertyName("katalogWyniku")] string OutputDirectory,
    [property: JsonPropertyName("pliki")] IReadOnlyList<string> Files);

public static class DocumentKinds
{
    public const string Contract = "umowa";
    public const string RejectionLetter = "pismo-odmowne";
}

public static class Ports
{
    public const string AnalystDecision = "DecyzjaAnalityka";
    public const string Committee = "Komitet";
    public const string Acceptance = "Akceptacja";
}
