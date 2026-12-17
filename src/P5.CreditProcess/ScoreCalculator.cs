using System.Text.Json.Serialization;
using AzureClub.Credit.Agent;
using AzureClub.Credit.Domain;

namespace AzureClub.P5.CreditProcess;

/// <summary>Wejście scoringu i wartość nieruchomości zapisane przy pierwszej ocenie, żeby ponowny scoring (inna kwota) nie wymagał ani modelu, ani BIK.</summary>
public sealed record AssessmentBasis(
    [property: JsonPropertyName("wejscie")] ScoringInput Input,
    [property: JsonPropertyName("wartoscNieruchomosci")] decimal PropertyValue);

/// <summary>Cała arytmetyka procesu: wyłącznie kod (scoring, LTV), bez udziału modelu.</summary>
public static class ScoreCalculator
{
    public static AssessmentBasis Build(LoanApplication application, AnalysisResult analysis, AppraisalReading appraisal, IReadOnlyList<BikEntry> bik, AnalystDecisions decisions)
    {
        var businessShare = decisions.BusinessShare() ?? 0m;
        var incomes = analysis.Incomes
            .Select(d => new IncomeInput(d.Kind, d.Amount, d.Kind == IncomeKind.Business ? businessShare : 1m, SourceRef(d.Source)))
            .ToList();

        var liabilities = analysis.Liabilities
            .Select(z => new LiabilityInput(z.Kind, z.Amount, z.Limit, SourceRef(z.Source)))
            .Concat(bik.Select(FromBikEntry))
            .ToList();

        var input = new ScoringInput(application.Id, incomes, liabilities, application.Amount, application.TermMonths, application.InterestRate);
        return new AssessmentBasis(input, appraisal.MarketValue);
    }

    public static CreditAssessment Assess(AssessmentBasis basis, CreditPolicy policy, decimal? amount = null)
    {
        var input = amount is { } a ? basis.Input with { Amount = a } : basis.Input;
        var scoring = Scoring.Calculate(input, policy);
        var ltv = Scoring.Ltv(input.Amount, basis.PropertyValue);
        return new CreditAssessment(input.ApplicationId, scoring, basis.PropertyValue, ltv, basis.Input.Amount);
    }

    private static string SourceRef(Source source) => $"{source.DocId}:{source.Page}";

    private static LiabilityInput FromBikEntry(BikEntry entry) => entry.Kind switch
    {
        LiabilityKind.CreditCard => new LiabilityInput(LiabilityKind.CreditCard, null, entry.Limit, Validator.BikFactSource),
        _ => new LiabilityInput(LiabilityKind.LoanInstallment, entry.Installment, null, Validator.BikFactSource),
    };
}
