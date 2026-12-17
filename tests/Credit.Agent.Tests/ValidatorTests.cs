using System.Text.Json;
using AzureClub.Credit.Domain;
using AzureClub.Shared;

namespace AzureClub.Credit.Agent.Tests;

public class ValidatorTests
{
    private static Validator NewValidator(TestSession session) => new(session.Services.Documents, session.Services.Policy);

    [Fact]
    public async Task Recommendation_with_facts_quotes_and_credit_score_numbers_passes()
    {
        var session = new TestSession();
        var (requested, alternative) = await session.ScoringAfterBikAsync();

        var errors = NewValidator(session).Check(session.Recommendation(requested, alternative), TestSession.Id, session.Registry);

        errors.ShouldBeEmpty(string.Join("; ", errors));
    }

    [Fact]
    public async Task Manually_changed_quote_rejects_recommendation()
    {
        var session = new TestSession();
        var (requested, alternative) = await session.ScoringAfterBikAsync();
        var facts = TestSession.DocumentFacts().ToList();
        facts[0] = facts[0] with { Source = facts[0].Source with { Quote = "Średnie wynagrodzenie netto z ostatnich 3 miesięcy: 8 240,16 zł" } };

        var errors = NewValidator(session).Check(session.Recommendation(requested, alternative, facts), TestSession.Id, session.Registry);

        errors.ShouldContain(b => b.Contains("nie występuje na tej stronie"));
    }

    [Fact]
    public async Task Quote_with_changed_case_and_NBSP_is_accepted()
    {
        var session = new TestSession();
        var (requested, alternative) = await session.ScoringAfterBikAsync();
        var facts = TestSession.DocumentFacts().ToList();
        facts[0] = facts[0] with { Source = facts[0].Source with { Quote = "ŚREDNIE  wynagrodzenie netto\u00A0z ostatnich 3 miesięcy:\n8\u00A0240,15 zł" } };

        var errors = NewValidator(session).Check(session.Recommendation(requested, alternative, facts), TestSession.Id, session.Registry);

        errors.ShouldBeEmpty(string.Join("; ", errors));
    }

    [Fact]
    public async Task Quote_on_wrong_page_or_in_nonexistent_document_is_rejected()
    {
        var session = new TestSession();
        var (requested, alternative) = await session.ScoringAfterBikAsync();
        var facts = TestSession.DocumentFacts().ToList();
        facts[0] = facts[0] with { Source = facts[0].Source with { Page = 1 } };
        facts[3] = facts[3] with { Source = facts[3].Source with { DocId = "D9" } };

        var errors = NewValidator(session).Check(session.Recommendation(requested, alternative, facts), TestSession.Id, session.Registry);

        errors.ShouldContain(b => b.Contains("D1 str. 1") && b.Contains("nie występuje"));
        errors.ShouldContain(b => b.Contains("D9"));
    }

    [Fact]
    public async Task Fact_amount_outside_quote_is_rejected()
    {
        var session = new TestSession();
        var (requested, alternative) = await session.ScoringAfterBikAsync();
        var facts = TestSession.DocumentFacts().ToList();
        facts[0] = facts[0] with { Amount = 8_240.14m };

        var errors = NewValidator(session).Check(session.Recommendation(requested, alternative, facts), TestSession.Id, session.Registry);

        errors.ShouldContain(b => b.Contains("nie występuje w cytacie"));
    }

    [Theory]
    [InlineData("240,15 zł", 240.15)]
    [InlineData("8 240", 8240.0)]
    public async Task Quote_truncating_number_on_page_is_rejected_even_though_it_is_page_substring(string quote, double amount)
    {
        var session = new TestSession();
        var (requested, alternative) = await session.ScoringAfterBikAsync();
        var facts = TestSession.DocumentFacts().ToList();
        facts[0] = facts[0] with { Amount = (decimal)amount, Source = facts[0].Source with { Quote = quote } };

        var errors = NewValidator(session).Check(session.Recommendation(requested, alternative, facts), TestSession.Id, session.Registry);

        errors.ShouldContain(b => b.Contains("w środku liczby"));
    }

    [Fact]
    public async Task Scoring_number_different_from_credit_score_result_is_rejected()
    {
        var session = new TestSession();
        var (requested, alternative) = await session.ScoringAfterBikAsync();

        var errors = NewValidator(session).Check(session.Recommendation(requested with { Dti = 50.9m }, alternative), TestSession.Id, session.Registry);

        errors.ShouldContain(b => b.Contains("ScoringWnioskowany.Dti") && b.Contains("credit_score"));
    }

    [Fact]
    public async Task Scoring_for_amount_without_credit_score_call_in_session_is_rejected()
    {
        var session = new TestSession();
        var (requested, alternative) = await session.ScoringAfterBikAsync(alternativeAmount: 250_000m);

        var errors = NewValidator(session).Check(session.Recommendation(requested, alternative with { Amount = 240_000m }), TestSession.Id, session.Registry);

        errors.ShouldContain(b => b.Contains("nie wykonano credit_score dla kwoty 240000.00"));
    }

    [Fact]
    public async Task Validator_takes_last_scoring_for_requested_amount_not_preliminary_before_BIK()
    {
        var session = new TestSession();
        var preliminary = (await session.ScoringAsync(420_000m, TestSession.DocumentLiabilities())).Deserialize<ScoringResult>(Json.Options)!;
        var (requested, alternative) = await session.ScoringAfterBikAsync();
        preliminary.Dti.ShouldBe(43.0m);

        NewValidator(session).Check(session.Recommendation(preliminary, alternative), TestSession.Id, session.Registry)
            .ShouldContain(b => b.Contains("ScoringWnioskowany.Dti"));
        NewValidator(session).Check(session.Recommendation(requested, alternative), TestSession.Id, session.Registry).ShouldBeEmpty();
    }

    [Fact]
    public async Task Scoring_income_without_matching_quoted_fact_is_rejected()
    {
        var session = new TestSession();
        var (requested, alternative) = await session.ScoringAfterBikAsync();
        var withoutContractIncome = TestSession.DocumentFacts().Where(f => f.Kind != FactKind.ContractIncome).ToList();

        var errors = NewValidator(session).Check(session.Recommendation(requested, alternative, withoutContractIncome), TestSession.Id, session.Registry);

        errors.ShouldContain(b => b.Contains("dochód „umowa_o_prace”") && b.Contains("D1 str. 2"));
    }

    [Fact]
    public async Task Recommendation_for_amount_other_than_requested_is_rejected()
    {
        var session = new TestSession();
        var (_, alternative) = await session.ScoringAfterBikAsync();

        var errors = NewValidator(session).Check(session.Recommendation(alternative, null), TestSession.Id, session.Registry);

        errors.ShouldContain(b => b.Contains("musi być kwotą wniosku"));
    }

    [Fact]
    public async Task Agent_does_not_decide_DecisionBelongsTo_must_be_analyst()
    {
        var session = new TestSession();
        var (requested, alternative) = await session.ScoringAfterBikAsync();

        var errors = NewValidator(session).Check(session.Recommendation(requested, alternative, decision: "agent"), TestSession.Id, session.Registry);

        errors.ShouldContain(b => b.Contains("DecyzjaNalezyDo"));
    }

    private static AnalysisResult Analysis(IReadOnlyList<OpenQuestion>? questions = null, IReadOnlyList<Fact>? facts = null) =>
        new(TestSession.Id, facts ?? TestSession.DocumentFacts(),
            [
                new DocumentIncome(IncomeKind.EmploymentContract, "Średnia netto", 8_240.15m, TestSession.DocumentFacts()[0].Source),
                new DocumentIncome(IncomeKind.Business, "Wpływ z faktury", 6_000m, TestSession.DocumentFacts()[1].Source),
            ],
            [
                new DocumentLiability(LiabilityKind.LeaseInstallment, "Rata leasingu", 1_180m, null, TestSession.DocumentFacts()[2].Source),
                new DocumentLiability(LiabilityKind.CreditCard, "Limit karty", null, 8_000m, TestSession.DocumentFacts()[3].Source),
            ],
            questions ?? [QuestionCodes.Get(QuestionCodes.BusinessUnder12M)!]);

    [Fact]
    public void Analysis_with_facts_incomes_liabilities_and_business_question_passes()
    {
        var validator = NewValidator(new TestSession());

        var errors = validator.Check(Analysis(), TestSession.Id);

        errors.ShouldBeEmpty(string.Join("; ", errors));
    }

    [Fact]
    public void Analysis_of_business_shorter_than_12_months_without_open_question_is_rejected()
    {
        var validator = NewValidator(new TestSession());

        var errors = validator.Check(Analysis(questions: []), TestSession.Id);

        errors.ShouldContain(b => b.Contains(QuestionCodes.BusinessUnder12M));
    }

    [Fact]
    public void Analysis_with_unknown_question_code_or_changed_quote_is_rejected()
    {
        var validator = NewValidator(new TestSession());
        var facts = TestSession.DocumentFacts().ToList();
        facts[2] = facts[2] with { Source = facts[2].Source with { Quote = "obciążenie 1 181,00 zł" } };

        var errors = validator.Check(Analysis(questions: [new OpenQuestion("INNY_KOD", "?", [])], facts: facts), TestSession.Id);

        errors.ShouldContain(b => b.Contains("nieznany kod"));
        errors.ShouldContain(b => b.Contains("nie występuje na tej stronie"));
    }

    [Fact]
    public void QuoteOnPage_checks_sources_of_custom_result_type_for_example_5()
    {
        var session = new TestSession();
        var validation = Validators.QuoteOnPage<Source>(session.Services.Documents, TestSession.Id, z => [z]);

        validation(new Source("D5", 3, "Wartość rynkowa lokalu: 560 000 zł")).ShouldBeEmpty();
        validation(new Source("D5", 3, "Wartość rynkowa lokalu: 650 000 zł")).ShouldNotBeEmpty();
    }
}
