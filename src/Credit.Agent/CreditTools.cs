using System.ComponentModel;
using System.Globalization;
using AzureClub.Credit.Domain;
using AzureClub.Shared;
using Microsoft.Extensions.AI;
using System.Text.Json.Serialization;

namespace AzureClub.Credit.Agent;

public sealed record IncomeArg(
    [property: JsonPropertyName("rodzaj")] [property: Description("umowa_o_prace albo dzialalnosc")] string Kind,
    [property: JsonPropertyName("kwota")] [property: Description("kwota z dokumentu lub cytatu: średnia netto z umowy albo średni miesięczny przychód z działalności (bez własnych przeliczeń)")] decimal Amount,
    [property: JsonPropertyName("udzial")] [property: Description("udział dochodu 0–1: dla umowy o pracę 1; dla działalności wynik decyzji analityka (0,5 albo 0)")] decimal Share,
    [property: JsonPropertyName("zrodloFaktu")] [property: Description("miejsce faktu: „D2:2” (dokument:strona) albo „BIK”")] string FactSource);

public sealed record LiabilityArg(
    [property: JsonPropertyName("rodzaj")] [property: Description("rata_kredytu, rata_leasingu albo karta_kredytowa")] string Kind,
    [property: JsonPropertyName("kwota")] [property: Description("kwota miesięcznej raty (dla rat)")] decimal? Amount,
    [property: Description("limit karty (dla karty_kredytowej; obciążenie liczy kod)")] decimal? Limit,
    [property: JsonPropertyName("zrodloFaktu")] [property: Description("miejsce faktu: „D2:2” (dokument:strona) albo „BIK”")] string FactSource);

/// <summary>Błąd użycia narzędzia zwracany modelowi jako wynik (<c>{ "blad": "…" }</c>), by mógł poprawić wywołanie.</summary>
public sealed record ToolError([property: JsonPropertyName("blad")] string Error);

/// <summary>
/// Narzędzia agenta kredytowego. Wniosek i zakres dokumentów pochodzą z domknięcia — narzędzia nie przyjmują identyfikatora wniosku,
/// więc model nie może sięgnąć po inny wniosek.
/// </summary>
public static class CreditTools
{
    public const string ListDocsName = "list_docs";
    public const string ReadDocName = "read_doc";
    public const string CreditScoreName = SessionCalls.CreditScore;
    public const string BikReportName = SessionCalls.BikReport;
    public const string ConsentRegistryName = "rejestr_zgod";

    /// <summary>Lista dokumentów wniosku (opcjonalnie zawężona do <paramref name="allowed"/>).</summary>
    public static AIFunction ListDocs(Documents documents, string applicationId, IReadOnlyCollection<string>? allowed = null)
    {
        var scope = Scope(documents, allowed);
        return Tools.Define(ListDocsName, "Zwraca listę dokumentów bieżącego wniosku: id, nazwa, liczba stron.",
            () => scope.List(applicationId));
    }

    /// <summary>
    /// Jedna strona dokumentu. <paramref name="allowed"/> zawęża narzędzie do wskazanych dokumentów
    /// (np. <c>["D5"]</c> w kroku „Operat” przykładu 5) — pozostałe dokumenty są dla narzędzia niewidoczne.
    /// </summary>
    public static AIFunction ReadDoc(Documents documents, string applicationId, IReadOnlyCollection<string>? allowed = null)
    {
        var scope = Scope(documents, allowed);
        return Tools.Define(ReadDocName, "Zwraca tekst jednej strony dokumentu bieżącego wniosku: docId, strona, tekst.",
            object (
                [Description("identyfikator dokumentu, np. D1")] string docId,
                [Description("numer strony od 1")] int strona) =>
            {
                try
                {
                    return scope.Page(applicationId, docId, strona);
                }
                catch (DocumentError e)
                {
                    return new ToolError(e.Message);
                }
            });
    }

    /// <summary>
    /// Deterministyczny scoring (<see cref="Scoring.Calculate"/>): model przekazuje fakty, wynik liczy kod.
    /// Źródło każdego faktu musi istnieć („D2:2” — strona dokumentu, „BIK” — pozycja z <c>bik_report</c> w tej sesji),
    /// a udział dochodu z działalności musi być zgodny z odpowiedzią analityka (<paramref name="businessShare"/>).
    /// </summary>
    public static AIFunction CreditScore(Documents documents, string applicationId, CreditPolicy policy, ToolCallRecorder registry, Func<decimal?> businessShare) =>
        Tools.Define(CreditScoreName,
            "Liczy scoring kredytowy (rata, dochód, zobowiązania, DTI, maksymalna rata i kwota) z faktów; wynik przepisuj bez zmian.",
            object (
                [Description("dochody z umowy o pracę i działalności")] List<IncomeArg> dochody,
                [Description("zobowiązania miesięczne: raty i karty kredytowe")] List<LiabilityArg> zobowiazania,
                [Description("kwota kredytu do sprawdzenia (kwota wniosku albo alternatywna)")] decimal kwota,
                [Description("okres kredytu w miesiącach (z wniosku)")] int okresMies,
                [Description("oprocentowanie roczne w procentach, np. 7,2 (z wniosku)")] decimal oprocentowanie) =>
            {
                try
                {
                    var application = documents.Application(applicationId);
                    if (okresMies != application.TermMonths || oprocentowanie != application.InterestRate)
                        return new ToolError($"Okres i oprocentowanie muszą być z wniosku: {application.TermMonths} mies., {Number(application.InterestRate)}% rocznie.");

                    var errors = CheckFacts(documents, applicationId, dochody, zobowiazania, registry, businessShare());
                    if (errors.Count > 0) return new ToolError(string.Join(" ", errors));

                    var input = new ScoringInput(applicationId,
                        [.. dochody.Select(d => new IncomeInput(d.Kind, d.Amount, d.Share, d.FactSource))],
                        [.. zobowiazania.Select(z => new LiabilityInput(z.Kind, z.Amount, z.Limit, z.FactSource))],
                        kwota, okresMies, oprocentowanie);
                    return Scoring.Calculate(input, policy);
                }
                catch (Exception e) when (e is ArgumentException or DocumentError)
                {
                    return new ToolError(e.Message);
                }
            });

    /// <summary>Raport BIK (usługa testowa). Zapytanie wymaga zgody klienta; hook odrzuca je wcześniej, a narzędzie chroni się także samo.</summary>
    public static AIFunction BikReport(BikService bik, CustomerConsents consents, string applicationId) =>
        Tools.Define(BikReportName, "Zwraca raport BIK klienta: instytucja, rodzaj, rata albo limit. Wymaga zarejestrowanej zgody klienta.",
            object () => consents.HasBikConsent(applicationId)
                ? bik.Report(applicationId)
                : new ToolError("Brak zarejestrowanej zgody klienta na zapytanie BIK."));

    /// <summary>Odczyt zgód klienta (zapis wyłącznie poleceniem analityka w konsoli).</summary>
    public static AIFunction ConsentRegistry(CustomerConsents consents, string applicationId) =>
        Tools.Define(ConsentRegistryName, "Zwraca zarejestrowane zgody klienta: bik (true/false) i dataZgody. Tylko odczyt.",
            () => consents.Read(applicationId));

    private static Documents Scope(Documents documents, IReadOnlyCollection<string>? allowed) =>
        allowed is { Count: > 0 } ? documents.Narrow([.. allowed]) : documents;

    private static string Number(decimal value) => value.ToString(CultureInfo.InvariantCulture);

    private static List<string> CheckFacts(Documents documents, string applicationId, IReadOnlyList<IncomeArg> incomes,
        IReadOnlyList<LiabilityArg> liabilities, ToolCallRecorder registry, decimal? analystShare)
    {
        var errors = new List<string>();
        var bikEntries = SessionCalls.BikEntries(registry);

        void CheckSource(string factSource, string description, decimal? amount)
        {
            if (string.Equals(factSource, Validator.BikFactSource, StringComparison.OrdinalIgnoreCase))
            {
                if (bikEntries.Count == 0)
                    errors.Add($"{description}: źródło „BIK” wymaga wcześniejszego raportu bik_report w tej sesji.");
                else if (amount is { } k && !bikEntries.Any(p => p.Installment == k || p.Limit == k))
                    errors.Add($"{description}: brak pozycji o kwocie {Number(k)} w raporcie BIK.");
                return;
            }

            var parts = factSource.Split(':');
            if (parts.Length != 2 || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var page))
                errors.Add($"{description}: zrodloFaktu „{factSource}” ma niepoprawny format (oczekiwano „D2:2” albo „BIK”).");
            else if (!documents.TryPage(applicationId, parts[0], page, out _, out var error))
                errors.Add($"{description}: {error}");
        }

        foreach (var income in incomes)
        {
            var description = $"Dochód „{income.Kind}”";
            CheckSource(income.FactSource, description, null);
            switch (income.Kind)
            {
                case IncomeKind.EmploymentContract when income.Share != 1m:
                    errors.Add($"{description}: udział dla umowy o pracę musi wynosić 1.");
                    break;
                case IncomeKind.Business when analystShare is null:
                    errors.Add($"{description}: działalność krótsza niż 12 miesięcy wymaga decyzji analityka — najpierw zadaj mu pytanie (opcje: „{QuestionCodes.AnswerInclude50}”, „{QuestionCodes.AnswerExclude}”).");
                    break;
                case IncomeKind.Business when income.Share != analystShare:
                    errors.Add($"{description}: udział musi wynikać z odpowiedzi analityka ({Number(analystShare!.Value)}), podano {Number(income.Share)}.");
                    break;
            }
        }

        foreach (var liability in liabilities)
            CheckSource(liability.FactSource, $"Zobowiązanie „{liability.Kind}”",
                liability.Kind == LiabilityKind.CreditCard ? liability.Limit : liability.Amount);

        return errors;
    }
}
