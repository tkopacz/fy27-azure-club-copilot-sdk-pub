using System.Text.Json;
using AzureClub.Credit.Domain;
using AzureClub.Shared;
using Microsoft.Extensions.AI;

namespace AzureClub.Credit.Agent.Tests;

/// <summary>Zestaw narzędzi jednej „sesji” bez modelu: te same narzędzia, które dostaje agent, opakowane rejestrem wywołań.</summary>
internal sealed class TestSession
{
    public const string Id = "W-2026-0412";

    public TestSession(decimal? businessShare = 0.5m, bool bikConsent = false)
    {
        var directory = Repo.Out("testy", Guid.NewGuid().ToString("N")[..8]);
        Services = new CreditServices(Repo.Data("kredyt"), Path.Combine(directory, "zgody.json"), resetConsents: true);
        if (bikConsent) Services.Consents.RegisterBik(Id);
        BusinessShare = businessShare;

        ListDocs = Registry.Wrap(CreditTools.ListDocs(Services.Documents, Id));
        ReadDoc = Registry.Wrap(CreditTools.ReadDoc(Services.Documents, Id));
        CreditScore = Registry.Wrap(CreditTools.CreditScore(Services.Documents, Id, Services.Policy, Registry, () => BusinessShare));
        BikReport = Registry.Wrap(CreditTools.BikReport(Services.Bik, Services.Consents, Id));
    }

    public CreditServices Services { get; }
    public ToolCallRecorder Registry { get; } = new();
    public decimal? BusinessShare { get; set; }
    public AIFunction ListDocs { get; }
    public AIFunction ReadDoc { get; }
    public AIFunction CreditScore { get; }
    public AIFunction BikReport { get; }

    public static List<IncomeArg> DocumentIncomes(decimal businessShare = 0.5m) =>
    [
        new(IncomeKind.EmploymentContract, 8_240.15m, 1m, "D1:2"),
        new(IncomeKind.Business, 6_000m, businessShare, "D2:4"),
    ];

    public static List<LiabilityArg> DocumentLiabilities() =>
    [
        new(LiabilityKind.LeaseInstallment, 1_180m, null, "D2:4"),
        new(LiabilityKind.CreditCard, null, 8_000m, "D4:1"),
    ];

    public static List<LiabilityArg> BikLiabilities() =>
    [
        new(LiabilityKind.CreditCard, null, 15_000m, "BIK"),
        new(LiabilityKind.LoanInstallment, 420m, null, "BIK"),
    ];

    public async Task<JsonElement> InvokeAsync(AIFunction tool, AIFunctionArguments? arguments = null)
    {
        var result = await tool.InvokeAsync(arguments ?? new AIFunctionArguments());
        return JsonSerializer.SerializeToElement(result, Json.Options);
    }

    public Task<JsonElement> ScoringAsync(decimal amount, IEnumerable<LiabilityArg> liabilities, List<IncomeArg>? incomes = null, int term = 300, decimal interestRate = 7.2m) =>
        InvokeAsync(CreditScore, new AIFunctionArguments
        {
            ["dochody"] = incomes ?? DocumentIncomes(),
            ["zobowiazania"] = liabilities.ToList(),
            ["kwota"] = amount,
            ["okresMies"] = term,
            ["oprocentowanie"] = interestRate,
        });

    /// <summary>Scoring jak w scenariuszu 3.10: najpierw wstępny (bez BIK), po zgodzie BIK dwa scoringi (kwota wniosku i alternatywna).</summary>
    public async Task<(ScoringResult Requested, ScoringResult Alternative)> ScoringAfterBikAsync(decimal alternativeAmount = 250_000m)
    {
        Services.Consents.RegisterBik(Id);
        await InvokeAsync(BikReport);
        var liabilities = DocumentLiabilities().Concat(BikLiabilities()).ToList();
        var requested = (await ScoringAsync(420_000m, liabilities)).Deserialize<ScoringResult>(Json.Options)!;
        var alternative = (await ScoringAsync(alternativeAmount, liabilities)).Deserialize<ScoringResult>(Json.Options)!;
        return (requested, alternative);
    }

    public static IReadOnlyList<Fact> DocumentFacts() =>
    [
        new(FactKind.ContractIncome, "Średnie wynagrodzenie netto", 8_240.15m, new Source("D1", 2, "Średnie wynagrodzenie netto z ostatnich 3 miesięcy: 8 240,15 zł")),
        new(FactKind.BusinessRevenue, "Wpływ z faktury", 6_000m, new Source("D2", 4, "2026-09-08 | Fabrikam sp. z o.o. — zapłata za fakturę | wpływ 6 000,00 zł")),
        new(FactKind.LeaseInstallment, "Rata leasingu", 1_180m, new Source("D2", 4, "2026-09-04 | Northwind Leasing — rata leasingowa | obciążenie 1 180,00 zł")),
        new(FactKind.CardLimit, "Limit karty kredytowej", 8_000m, new Source("D4", 1, "§ 2. Limit karty kredytowej: 8 000,00 zł.")),
        new(FactKind.BusinessStartDate, "Data rozpoczęcia działalności", null, new Source("D3", 1, "Data rozpoczęcia działalności: 2.03.2026")),
    ];

    public Recommendation Recommendation(ScoringResult requested, ScoringResult? alternative, IReadOnlyList<Fact>? facts = null, string decision = "analityk") =>
        new(Id, facts ?? DocumentFacts(), requested, alternative,
            ["DTI powyżej limitu 40%"], ["Zgoda na BIK zarejestrowana"], "Kwota do 250 000 zł", "Kwota wniosku przekracza limit DTI.", decision);
}
