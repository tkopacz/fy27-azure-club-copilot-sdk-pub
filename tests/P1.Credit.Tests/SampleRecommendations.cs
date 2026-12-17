using AzureClub.Credit.Domain;
using AzureClub.Shared;

namespace AzureClub.P1.Credit.Tests;

internal static class SampleRecommendations
{
    public const string Id = "W-2026-0412";

    public const string QuoteD1 = "Średnie wynagrodzenie netto z ostatnich 3 miesięcy: 8 240,15 zł";

    public static ScoringResult Scoring(decimal amount, decimal installment, decimal dti, bool withinPolicy) =>
        new(amount, installment, 10_340.15m, 4_446.31m, dti, 40m, withinPolicy, 1_846.06m, 256_543.78m);

    public static Recommendation Preliminary() => new(
        Id,
        [new Fact("dochod_umowa_o_prace", "Dochód z umowy o pracę", 8_240.15m, new Source("D1", 2, QuoteD1))],
        Scoring(420_000m, 3_022.27m, 43.0m, withinPolicy: false),
        Scoring(370_000m, 2_662.01m, 39.5m, withinPolicy: true),
        ["DTI 43,0% przekracza limit 40%"],
        ["Brak zgody klienta na zapytanie BIK."],
        "Kwota do 370 000 zł (wstępnie)",
        "Ocena wstępna bez danych BIK.",
        "analityk");

    public static Recommendation AfterBik() => Preliminary() with
    {
        RequestedScoring = Scoring(420_000m, 3_022.27m, 51.4m, withinPolicy: false),
        AlternativeScoring = Scoring(250_000m, 1_798.97m, 39.5m, withinPolicy: true),
        AnalystQuestionsAndDecisions = [],
        Proposal = "Kwota do 250 000 zł",
        Justification = "Po uwzględnieniu BIK DTI dla 420 000 zł wynosi 51,4%.",
    };
}

/// <summary>Sesja oceny odtwarzająca z góry przygotowane wyniki tur (bez modelu).</summary>
internal sealed class FakeEvaluationSession(params TurnResult<Recommendation>[] results) : IEvaluationSession
{
    private readonly Queue<TurnResult<Recommendation>> _results = new(results);

    public List<string> Commands { get; } = [];

    public Task<TurnResult<Recommendation>> EvaluateAsync(CancellationToken ct)
    {
        Commands.Add("ocena");
        return Task.FromResult(_results.Dequeue());
    }

    public Task<TurnResult<Recommendation>> ContinueAsync(string command, CancellationToken ct)
    {
        Commands.Add(command);
        return Task.FromResult(_results.Dequeue());
    }

    public static TurnResult<Recommendation> Succeeded(Recommendation recommendation) => TurnResult<Recommendation>.Success(recommendation, TimeSpan.FromSeconds(1), 0);
}
