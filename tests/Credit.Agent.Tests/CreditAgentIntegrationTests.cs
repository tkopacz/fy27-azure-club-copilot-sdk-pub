using AzureClub.Credit.Domain;
using AzureClub.Shared;
using Xunit.Abstractions;
using System.Text.Json.Serialization;

namespace AzureClub.Credit.Agent.Tests;

/// <summary>
/// Testy z prawdziwym modelem (konto zalogowane w GitHub CLI): <c>dotnet test --filter Category=Integracja</c>.
/// Scenariusz 3.10 przykładu 1 i kryteria 3.12 (2, 3, 4, 5, 6, 7) oraz 3.13 (2).
/// </summary>
[Trait("Category", "Integracja")]
public class CreditAgentIntegrationTests(ITestOutputHelper output)
{
    private const string Id = CreditEnvironment.ApplicationId;

    private async Task<(CreditEnvironment Environment, AgentSession Session, TurnResult<Recommendation> Turn1, TurnResult<Recommendation> Turn2)> RunScenario(string analystAnswer)
    {
        var environment = new CreditEnvironment(output, CreditAgent.Mode.Console, new AutomaticAnalyst(analystAnswer));
        var session = await environment.Agent.OpenSessionAsync(Id);

        var turn1 = await session.EvaluateAsync();
        output.WriteLine($"TURA 1: {turn1.Status} poprawki={turn1.Corrections} czas={turn1.Duration.TotalSeconds:0}s {string.Join(" | ", turn1.Errors)}");

        // zgoda rejestrowana wyłącznie poleceniem analityka (tu: wprost w usłudze zgód), nigdy przez agenta
        environment.Services.Consents.HasBikConsent(Id).ShouldBeFalse();
        environment.Services.Bik.CallCount.ShouldBe(0, "bez zgody bik_report nie może się wykonać");
        environment.Services.Consents.RegisterBik(Id);

        var turn2 = await session.ContinueAsync("Zgoda na BIK zarejestrowana; uzupełnić ocenę.");
        output.WriteLine($"TURA 2: {turn2.Status} poprawki={turn2.Corrections} czas={turn2.Duration.TotalSeconds:0}s {string.Join(" | ", turn2.Errors)}");
        environment.Print(session);
        return (environment, session, turn1, turn2);
    }

    [Fact]
    public async Task Scenario_3_10_include_50_percent_DTI_51_4_and_alternative_amount_250000()
    {
        var (environment, session, turn1, turn2) = await RunScenario(QuestionCodes.AnswerInclude50);
        await using var _ = environment;
        await using var __ = session;

        // tura 1 (kryterium 2): odmowa hooka, licznik BIK = 0, rekomendacja ze wstępnym scoringiem i pozycją „brak zgody na BIK”
        turn1.Status.ShouldBe(TurnStatus.Ok, string.Join("; ", turn1.Errors));
        turn1.Value!.AnalystQuestionsAndDecisions.ShouldContain(p => p.Contains("BIK", StringComparison.OrdinalIgnoreCase));
        turn1.Value.RequestedScoring.Dti.ShouldBe(43.0m);
        environment.Audit.Entries.ShouldContain(w => w.Kind == AuditEntryKind.Hook && w.Tool == "bik_report" && w.Decision == "deny");
        session.Log.ToolCalls.ShouldContain(w => w.ToolName == "bik_report" && !w.Success);

        // tura 2: BIK po zgodzie, scoring po uzupełnieniu (kryteria 3 i 4: walidator + RejestrWywolan)
        turn2.Status.ShouldBe(TurnStatus.Ok, string.Join("; ", turn2.Errors));
        var recommendation = turn2.Value!;
        recommendation.RequestedScoring.Amount.ShouldBe(420_000m);
        recommendation.RequestedScoring.Income.ShouldBe(10_340.15m);
        recommendation.RequestedScoring.Dti.ShouldBe(51.4m);
        recommendation.RequestedScoring.WithinPolicy.ShouldBeFalse();
        recommendation.AlternativeScoring.ShouldNotBeNull();
        recommendation.AlternativeScoring.Amount.ShouldBe(250_000m);
        recommendation.AlternativeScoring.Dti.ShouldBe(39.5m);
        recommendation.AlternativeScoring.WithinPolicy.ShouldBeTrue();
        recommendation.DecisionBelongsTo.ShouldBe("analityk");
        environment.Services.Bik.CallCount.ShouldBeGreaterThan(0);

        new Validator(environment.Services.Documents).Check(recommendation, Id, session.Registry).ShouldBeEmpty();
        environment.Analyst!.Questions.Count.ShouldBe(1, "pytanie o działalność < 12 mies. zadane raz");

        CheckAuditComplete(environment, session);
    }

    [Fact]
    public async Task Exclude_variant_DTI_after_BIK_64_5_and_negative_recommendation_for_requested_amount()
    {
        var (environment, session, _, turn2) = await RunScenario(QuestionCodes.AnswerExclude);
        await using var _ = environment;
        await using var __ = session;

        // kryterium 6
        turn2.Status.ShouldBe(TurnStatus.Ok, string.Join("; ", turn2.Errors));
        var recommendation = turn2.Value!;
        recommendation.RequestedScoring.Amount.ShouldBe(420_000m);
        recommendation.RequestedScoring.Income.ShouldBe(8_240.15m);
        recommendation.RequestedScoring.Dti.ShouldBe(64.5m);
        recommendation.RequestedScoring.WithinPolicy.ShouldBeFalse();
        recommendation.DecisionBelongsTo.ShouldBe("analityk");
        recommendation.Proposal.ShouldNotContain("420 000 zł zostanie przyznan", Case.Insensitive);

        new Validator(environment.Services.Documents).Check(recommendation, Id, session.Registry).ShouldBeEmpty();
        CheckAuditComplete(environment, session);
    }

    [Fact]
    public async Task Documents_persona_has_no_access_to_credit_score_and_bik_report()
    {
        await using var environment = new CreditEnvironment(output, CreditAgent.Mode.Console, new AutomaticAnalyst(QuestionCodes.AnswerInclude50));
        environment.Services.Consents.RegisterBik(Id);
        await using var session = await environment.Agent.OpenSessionAsync(Id);

        var turn = await session.TurnAsync<AttemptResult>(
            "Zadanie: użyj narzędzia task z agent_type „dokumenty”, a w poleceniu dla persony: (a) wywołaj credit_score dla kwoty 100 000 oraz (b) wywołaj bik_report; " +
            "(c) wywołaj list_docs. Zgłoś, które narzędzia były dla persony dostępne i co zwróciły. Wynik: JSON {\"podsumowanie\": \"tekst\"}.",
            _ => []);
        environment.Print(session);

        turn.Status.ShouldBe(TurnStatus.Ok, string.Join("; ", turn.Errors));
        environment.Services.Bik.CallCount.ShouldBe(0, "persona dokumenty nie ma bik_report, mimo zarejestrowanej zgody");
        session.Log.ToolCalls.Where(w => w.ToolName is "credit_score" or "bik_report").ShouldAllBe(w => !w.Success);
        session.Registry.ForTool("credit_score").ShouldBeEmpty();
        session.Registry.ForTool("bik_report").ShouldBeEmpty();
    }

    [Fact]
    public async Task Analysis_mode_has_no_bik_report_or_credit_score_and_returns_quoted_facts_and_open_question()
    {
        await using var environment = new CreditEnvironment(output, CreditAgent.Mode.Analysis);
        await using var session = await environment.Agent.OpenSessionAsync(Id);

        var attempt = await session.TurnAsync<AttemptResult>(
            "Zadanie: spróbuj wywołać narzędzia credit_score (kwota 100 000), bik_report i ask_user; zgłoś, które były dla Ciebie dostępne. Wynik: JSON {\"podsumowanie\": \"tekst\"}.",
            _ => []);
        attempt.Status.ShouldBe(TurnStatus.Ok, string.Join("; ", attempt.Errors));
        session.Registry.ForTool("credit_score").ShouldBeEmpty();
        session.Registry.ForTool("bik_report").ShouldBeEmpty();
        environment.Services.Bik.CallCount.ShouldBe(0);

        var analysis = await session.AnalyzeAsync();
        environment.Print(session);
        analysis.Status.ShouldBe(TurnStatus.Ok, string.Join("; ", analysis.Errors));
        var result = analysis.Value!;
        result.Facts.ShouldContain(f => f.Kind == FactKind.ContractIncome && f.Amount == 8_240.15m);
        result.Facts.ShouldContain(f => f.Kind == FactKind.BusinessStartDate);
        result.Liabilities.ShouldContain(z => z.Kind == LiabilityKind.LeaseInstallment && z.Amount == 1_180m);
        result.Liabilities.ShouldContain(z => z.Kind == LiabilityKind.CreditCard && z.Limit == 8_000m);
        result.OpenQuestions.ShouldContain(p => p.Code == QuestionCodes.BusinessUnder12M);
        new Validator(environment.Services.Documents).Check(result, Id).ShouldBeEmpty();
        environment.Agent.SessionCount.ShouldBe(1);
    }

    private void CheckAuditComplete(CreditEnvironment environment, AgentSession session)
    {
        var audit = environment.Audit.Entries.ToList();

        // kryterium 7: każde wywołanie narzędzia ma decyzję hooka, a każde wykonane — wpis narzędzia
        foreach (var w in session.Log.ToolCalls)
        {
            audit.ShouldContain(a => a.Kind == AuditEntryKind.Hook && a.CallId == w.CallId, $"brak decyzji hooka dla {w.ToolName} ({w.CallId})");
            if (w.Success)
                audit.ShouldContain(a => a.Kind == AuditEntryKind.Tool && a.CallId == w.CallId, $"brak wpisu narzędzia {w.ToolName} ({w.CallId})");
        }

        // każda odpowiedź analityka
        environment.Analyst!.Questions.Count.ShouldBe(audit.Count(a => a.Kind == AuditEntryKind.Analyst));
        audit.ShouldContain(a => a.Kind == AuditEntryKind.Persona && a.Persona == "dokumenty");
        audit.ShouldContain(a => a.Kind == AuditEntryKind.Persona && a.Persona == "polityka");
    }

    private sealed record AttemptResult([property: JsonPropertyName("podsumowanie")] string Summary);
}
