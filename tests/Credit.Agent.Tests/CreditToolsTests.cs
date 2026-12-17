using System.Text.Json;
using AzureClub.Credit.Domain;
using AzureClub.Shared;
using Microsoft.Extensions.AI;

namespace AzureClub.Credit.Agent.Tests;

public class CreditToolsTests
{
    private static string Error(JsonElement result) => result.GetProperty("blad").GetString() ?? "";

    [Fact]
    public async Task Scoring_before_BIK_reproduces_table_3_3_for_requested_amount_and_50_percent_decision()
    {
        var session = new TestSession(businessShare: 0.5m);

        var result = (await session.ScoringAsync(420_000m, TestSession.DocumentLiabilities())).Deserialize<ScoringResult>(Json.Options)!;

        result.Installment.ShouldBe(3_022.27m);
        result.Income.ShouldBe(10_340.15m);
        result.Dti.ShouldBe(43.0m);
        result.WithinPolicy.ShouldBeFalse();
    }

    [Fact]
    public async Task Scoring_after_BIK_gives_DTI_51_4_and_alternative_amount_within_policy()
    {
        var session = new TestSession();

        var (requested, alternative) = await session.ScoringAfterBikAsync();

        requested.Dti.ShouldBe(51.4m);
        requested.MaxInstallment.ShouldBe(1_846.06m);
        requested.MaxAmount.ShouldBe(256_543.78m);
        alternative.Installment.ShouldBe(1_798.97m);
        alternative.Dti.ShouldBe(39.5m);
        alternative.WithinPolicy.ShouldBeTrue();
    }

    [Fact]
    public async Task Scoring_after_BIK_without_business_income_gives_DTI_64_5()
    {
        var session = new TestSession(businessShare: 0m);
        session.Services.Consents.RegisterBik(TestSession.Id);
        await session.InvokeAsync(session.BikReport);

        var result = (await session.ScoringAsync(420_000m,
            TestSession.DocumentLiabilities().Concat(TestSession.BikLiabilities()),
            TestSession.DocumentIncomes(businessShare: 0m))).Deserialize<ScoringResult>(Json.Options)!;

        result.Income.ShouldBe(8_240.15m);
        result.Dti.ShouldBe(64.5m);
    }

    [Fact]
    public async Task Business_income_without_analyst_decision_is_rejected_with_question_to_analyst()
    {
        var session = new TestSession(businessShare: null);

        var result = await session.ScoringAsync(420_000m, TestSession.DocumentLiabilities());

        Error(result).ShouldContain("decyzji analityka");
    }

    [Fact]
    public async Task Share_different_from_analyst_answer_is_rejected()
    {
        var session = new TestSession(businessShare: 0m);

        var result = await session.ScoringAsync(420_000m, TestSession.DocumentLiabilities(), TestSession.DocumentIncomes(businessShare: 0.5m));

        Error(result).ShouldContain("odpowiedzi analityka");
    }

    [Fact]
    public async Task BIK_source_without_bik_report_in_session_is_rejected()
    {
        var session = new TestSession();

        var result = await session.ScoringAsync(420_000m, TestSession.DocumentLiabilities().Concat(TestSession.BikLiabilities()));

        Error(result).ShouldContain("bik_report");
    }

    [Fact]
    public async Task Fact_source_outside_document_and_wrong_term_are_rejected()
    {
        var session = new TestSession();
        var badSource = TestSession.DocumentLiabilities();
        badSource[0] = badSource[0] with { FactSource = "D2:9" };

        Error(await session.ScoringAsync(420_000m, badSource)).ShouldContain("str.");
        Error(await session.ScoringAsync(420_000m, TestSession.DocumentLiabilities(), term: 240)).ShouldContain("300");
        foreach (var call in session.Registry.ForTool("credit_score"))
            call.Result!.Value.TryGetProperty("blad", out var error).ShouldBeTrue();
    }

    [Fact]
    public async Task BikReport_without_consent_returns_error_and_does_not_increment_counter_and_after_consent_returns_entries()
    {
        var session = new TestSession();

        var denial = await session.InvokeAsync(session.BikReport);
        Error(denial).ShouldBe("Brak zarejestrowanej zgody klienta na zapytanie BIK.");
        session.Services.Bik.CallCount.ShouldBe(0);

        session.Services.Consents.RegisterBik(TestSession.Id);
        var report = await session.InvokeAsync(session.BikReport);
        report.GetArrayLength().ShouldBe(2);
        session.Services.Bik.CallCount.ShouldBe(1);
    }

    [Fact]
    public async Task ReadDoc_narrowed_to_D5_does_not_show_other_documents()
    {
        var session = new TestSession();
        var readDoc = session.Registry.Wrap(CreditTools.ReadDoc(session.Services.Documents, TestSession.Id, ["D5"]));
        var listDocs = CreditTools.ListDocs(session.Services.Documents, TestSession.Id, ["D5"]);

        var d5 = await session.InvokeAsync(readDoc, new AIFunctionArguments { ["docId"] = "D5", ["strona"] = 3 });
        var d1 = await session.InvokeAsync(readDoc, new AIFunctionArguments { ["docId"] = "D1", ["strona"] = 1 });
        var list = await session.InvokeAsync(listDocs);

        d5.GetProperty("tekst").GetString()!.ShouldContain("Wartość rynkowa lokalu: 560 000 zł");
        Error(d1).ShouldContain("poza zakresem");
        list.GetArrayLength().ShouldBe(1);
        list[0].GetProperty("id").GetString().ShouldBe("D5");
    }

    [Fact]
    public async Task ReadDoc_returns_error_for_page_outside_document_and_each_page_fits_2000_B_limit()
    {
        var session = new TestSession();

        var outside = await session.InvokeAsync(session.ReadDoc, new AIFunctionArguments { ["docId"] = "D1", ["strona"] = 3 });
        Error(outside).ShouldContain("2 str.");

        foreach (var document in session.Services.Documents.List(TestSession.Id))
            for (var page = 1; page <= document.PageCount; page++)
            {
                var result = await session.InvokeAsync(session.ReadDoc, new AIFunctionArguments { ["docId"] = document.Id, ["strona"] = page });
                System.Text.Encoding.UTF8.GetByteCount(result.GetRawText())
                    .ShouldBeLessThan(2000, $"{document.Id} str. {page} musi mieścić się w limicie large output");
            }
    }

    [Fact]
    public async Task RejestrZgod_returns_consent_state_without_write_access()
    {
        var session = new TestSession();
        var consentRegistry = CreditTools.ConsentRegistry(session.Services.Consents, TestSession.Id);

        (await session.InvokeAsync(consentRegistry)).GetProperty("bik").GetBoolean().ShouldBeFalse();
        consentRegistry.JsonSchema.GetProperty("properties").EnumerateObject().ShouldBeEmpty();
    }
}
