namespace P2.Ksef.Tests;

public class RoutingTests
{
    private static readonly KsefReferenceData Data = TestData.Ksef;

    [Fact]
    public void Forty_invoices_split_into_27_rules_1_EUR_and_12_for_agent()
    {
        var decisions = Data.LoadInbox().Select(f => (Invoice: f, Decision: SupplierRules.Decide(f, Data.Suppliers))).ToList();

        decisions.Count.ShouldBe(40);
        decisions.Count(d => d.Decision.Route == InvoiceRoute.Rule).ShouldBe(27);
        decisions.Count(d => d.Decision.Route == InvoiceRoute.Queue).ShouldBe(1);
        decisions.Count(d => d.Decision.Route == InvoiceRoute.Agent).ShouldBe(12);

        decisions.Single(d => d.Decision.Route == InvoiceRoute.Queue).Invoice.Currency.ShouldBe("EUR");
        decisions.Where(d => d.Decision.Route == InvoiceRoute.Agent).Select(d => d.Invoice.Number).ShouldBe(
        [
            "FA/2026/11/0143", "FA/2026/11/0147", "FA/2026/11/0149", "FA/2026/11/0152", "FA/2026/11/0155", "FA/2026/11/0158",
            "FA/2026/11/0160", "FA/2026/11/0163", "FA/2026/11/0166", "FA/2026/11/0169", "FA/2026/11/0171", "FA/2026/11/0175",
        ]);
    }

    [Fact]
    public void Rule_postings_pass_validator_with_confidence_1()
    {
        var validator = new Validator(Data);
        var invoices = Data.LoadInbox().Where(f => SupplierRules.Decide(f, Data.Suppliers).Route == InvoiceRoute.Rule).ToList();

        invoices.Count.ShouldBe(27);
        foreach (var invoice in invoices)
        {
            var posting = SupplierRules.Decide(invoice, Data.Suppliers).Posting!;
            posting.Confidence.ShouldBe(1m);
            posting.Lines.Count.ShouldBe(invoice.Lines.Count);
            posting.Lines.ShouldAllBe(p => p.Sources.Contains("polityka:regula-dostawcy"));
            validator.Check(invoice, posting).IsValid.ShouldBeTrue(invoice.Number);
        }
    }

    [Fact]
    public void Rent_rule_posts_to_402_06_with_MPK_ADMIN()
    {
        var invoice = Data.LoadInbox().First(f => f.Seller.Name.StartsWith("Adventure Works", StringComparison.Ordinal));

        var posting = SupplierRules.Decide(invoice, Data.Suppliers).Posting!;

        posting.Lines.ShouldAllBe(p => p.Account == "402-06" && p.Mpk == "ADMIN");
        posting.Lines.Sum(p => p.NetAmount).ShouldBe(invoice.NetTotal);
    }

    [Fact]
    public void Non_PLN_currency_goes_to_queue_even_with_matching_rule()
    {
        var invoice = Data.LoadInbox().Single(f => f.Currency == "EUR");
        Data.Suppliers.Find(invoice.Seller.Nip)!.Rule.ShouldNotBeNull();

        var decision = SupplierRules.Decide(invoice, Data.Suppliers);

        decision.Route.ShouldBe(InvoiceRoute.Queue);
        decision.Posting.ShouldBeNull();
        decision.Reason.ShouldNotBeNull().ShouldContain("EUR");
    }

    [Fact]
    public void Line_outside_rule_sends_invoice_to_agent()
    {
        var invoice = Data.LoadInbox().First(f => SupplierRules.Decide(f, Data.Suppliers).Route == InvoiceRoute.Rule);
        var lines = invoice.Lines.Append(invoice.Lines[0] with { Number = 99, Name = "Kaucja za klucze" }).ToList();

        SupplierRules.Decide(invoice with { Lines = lines }, Data.Suppliers).Route.ShouldBe(InvoiceRoute.Agent);
    }

    [Fact]
    public void Unknown_supplier_goes_to_agent()
    {
        var wingtip = TestData.Invoice("FA/2026/11/0147");

        SupplierRules.Decide(wingtip, Data.Suppliers).Route.ShouldBe(InvoiceRoute.Agent);
    }

    [Fact]
    public void Bulk_acceptance_from_confidence_0_9_and_only_with_valid_validation()
    {
        var invoice = TestData.Invoice("FA/2026/11/0147");
        var validator = new Validator(Data);
        var valid = TestData.Valid0147(invoice, 0.9m);
        Routing.Resolve(valid, validator.Check(invoice, valid)).Outcome.ShouldBe(InvoiceOutcome.Accepted);

        var uncertain = valid with { Confidence = 0.89m };
        var verdict = Routing.Resolve(uncertain, validator.Check(invoice, uncertain));
        verdict.Outcome.ShouldBe(InvoiceOutcome.Queued);
        verdict.Reasons.ShouldContain(p => p.Contains("pewność", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Questions_for_accountant_go_to_queue_reasons()
    {
        var invoice = TestData.Invoice("FA/2026/11/0171");
        var validator = new Validator(Data);
        var posting = TestData.Posting(invoice, "409-02", "ADMIN", 0.4m) with { QuestionsForAccountant = ["Czego dotyczy umowa 12/2026?"] };

        var verdict = Routing.Resolve(posting, validator.Check(invoice, posting));

        verdict.Outcome.ShouldBe(InvoiceOutcome.Queued);
        verdict.Reasons.ShouldContain(p => p.Contains("umowa 12/2026", StringComparison.Ordinal));
    }
}
