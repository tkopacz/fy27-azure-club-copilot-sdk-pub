using AzureClub.Credit.Domain;
using System.Text.Json.Serialization;

namespace AzureClub.Credit.Agent;

/// <summary>Dochód znaleziony w dokumentach: <see cref="Amount"/> to kwota z cytatu (np. średni miesięczny przychód), bez udziałów — udział z polityki i decyzji analityka dolicza scoring.</summary>
public sealed record DocumentIncome([property: JsonPropertyName("rodzaj")] string Kind, [property: JsonPropertyName("opis")] string Description, [property: JsonPropertyName("kwota")] decimal Amount, [property: JsonPropertyName("zrodlo")] Source Source);

/// <summary>Zobowiązanie znalezione w dokumentach: rata (<see cref="Amount"/>) albo limit karty (<see cref="Limit"/>).</summary>
public sealed record DocumentLiability([property: JsonPropertyName("rodzaj")] string Kind, [property: JsonPropertyName("opis")] string Description, [property: JsonPropertyName("kwota")] decimal? Amount, decimal? Limit, [property: JsonPropertyName("zrodlo")] Source Source);

/// <summary>Pytanie, na które w trybie <c>Analiza</c> odpowiada proces (kod z listy w skillu), a nie analityk w konsoli.</summary>
public sealed record OpenQuestion([property: JsonPropertyName("kod")] string Code, [property: JsonPropertyName("opis")] string Description, [property: JsonPropertyName("opcje")] IReadOnlyList<string> Options);

/// <summary>Wynik trybu <c>Analiza</c>: wyłącznie to, co wynika z dokumentów (bez BIK, scoringu i rekomendacji).</summary>
public sealed record AnalysisResult(
    [property: JsonPropertyName("wniosekId")] string ApplicationId,
    [property: JsonPropertyName("fakty")] IReadOnlyList<Fact> Facts,
    [property: JsonPropertyName("dochody")] IReadOnlyList<DocumentIncome> Incomes,
    [property: JsonPropertyName("zobowiazania")] IReadOnlyList<DocumentLiability> Liabilities,
    [property: JsonPropertyName("pytaniaOtwarte")] IReadOnlyList<OpenQuestion> OpenQuestions);

/// <summary>Rodzaje faktów wyszukiwanych w dokumentach (te same nazwy w skillu <c>polityka-kredytowa</c>).</summary>
public static class FactKind
{
    public const string ContractIncome = "dochod_umowa_o_prace";
    public const string BusinessRevenue = "przychod_dzialalnosc";
    public const string BusinessStartDate = "data_rozpoczecia_dzialalnosci";
    public const string LeaseInstallment = "rata_leasingu";
    public const string LoanInstallment = "rata_kredytu";
    public const string CardLimit = "limit_karty_kredytowej";
}
