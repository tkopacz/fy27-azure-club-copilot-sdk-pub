using AzureClub.Shared;

namespace AzureClub.Credit.Agent.Tests;

public class DocumentsTests
{
    private static Documents Create() => new(Repo.Data("kredyt"));

    [Fact]
    public void List_contains_D1_to_D5_with_page_counts_from_table_3_3()
    {
        var list = Create().List("W-2026-0412");

        list.Select(d => (d.Id, d.PageCount)).ShouldBe([("D1", 2), ("D2", 4), ("D3", 1), ("D4", 2), ("D5", 3)]);
    }

    [Fact]
    public void Document_page_has_only_text_of_that_page_with_verbatim_amounts()
    {
        var documents = Create();

        documents.Page("W-2026-0412", "D1", 2).Text.ShouldContain("Średnie wynagrodzenie netto z ostatnich 3 miesięcy: 8 240,15 zł");
        documents.Page("W-2026-0412", "D5", 3).Text.ShouldContain("Wartość rynkowa lokalu: 560 000 zł");
        documents.Page("W-2026-0412", "D5", 3).Text.ShouldNotContain("strona");
        documents.Page("W-2026-0412", "d3", 1).Text.ShouldContain("Data rozpoczęcia działalności: 2.03.2026");
    }

    [Theory]
    [InlineData("D1", 0)]
    [InlineData("D1", 3)]
    [InlineData("D9", 1)]
    public void Page_outside_document_or_unknown_document_raises_document_error(string docId, int page)
    {
        Should.Throw<DocumentError>(() => Create().Page("W-2026-0412", docId, page));
    }

    [Theory]
    [InlineData("W-9999-0000")]
    [InlineData("..\\..\\Directory.Build")]
    [InlineData("W-2026-0412/../W-2026-0412")]
    public void Unknown_or_unsafe_application_id_is_rejected(string applicationId)
    {
        Should.Throw<DocumentError>(() => Create().List(applicationId));
    }

    [Fact]
    public void Narrow_to_D5_hides_other_documents_but_does_not_change_full_view()
    {
        var full = Create();
        var onlyD5 = full.Narrow("D5");

        onlyD5.List("W-2026-0412").Select(d => d.Id).ShouldBe(["D5"]);
        onlyD5.Page("W-2026-0412", "D5", 1).DocId.ShouldBe("D5");
        Should.Throw<DocumentError>(() => onlyD5.Page("W-2026-0412", "D1", 1)).Message.ShouldContain("poza zakresem");
        full.List("W-2026-0412").Count.ShouldBe(5);
    }

    [Fact]
    public void Application_has_loan_parameters_from_specification()
    {
        var application = Create().Application("W-2026-0412");

        application.Amount.ShouldBe(420_000m);
        application.TermMonths.ShouldBe(300);
        application.InterestRate.ShouldBe(7.2m);
        application.ApplicationDate.ShouldBe(new DateOnly(2026, 9, 14));
    }
}

public class QuoteTextTests
{
    [Theory]
    [InlineData("8 240,15 zł", "8\u00A0240,15\u00A0zł")]
    [InlineData("Wartość rynkowa lokalu: 560 000 zł", "WARTOŚĆ   RYNKOWA\nlokalu:\t560\u202F000 zł")]
    [InlineData("rata leasingowa | obciążenie 1 180,00 zł", "  RATA leasingowa  |\r\nobciążenie 1 180,00 zł  ")]
    public void Normalization_ignores_whitespace_NBSP_and_case(string pageText, string quote)
    {
        QuoteText.Contains(pageText, quote).ShouldBeTrue();
    }

    [Theory]
    [InlineData("8 240,15 zł", "8 240,16 zł")]
    [InlineData("8 240,15 zł", "8240,15 zł")]
    [InlineData("abc", "")]
    public void Changed_number_joined_digits_or_empty_quote_do_not_match(string pageText, string quote)
    {
        QuoteText.Contains(pageText, quote).ShouldBeFalse();
    }
}
