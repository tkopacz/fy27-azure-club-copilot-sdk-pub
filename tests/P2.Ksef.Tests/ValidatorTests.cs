namespace P2.Ksef.Tests;

public class ValidatorTests
{
    private static readonly KsefReferenceData Data = TestData.Ksef;
    private static readonly Validator Validator = new(Data);

    private static Posting Valid0147(Invoice invoice) => TestData.Valid0147(invoice);

    [Fact]
    public void Policy_compliant_posting_passes_validation()
    {
        var invoice = TestData.Invoice("FA/2026/11/0147");

        var result = Validator.Check(invoice, Valid0147(invoice));

        result.IsValid.ShouldBeTrue(string.Join("; ", result.ModelErrors.Concat(result.DataErrors)));
    }

    [Fact]
    public void Inactive_account_is_never_accepted()
    {
        var invoice = TestData.Invoice("FA/2026/11/0152");
        var posting = TestData.Posting(invoice, "402-09", "IT", confidence: 1m);

        var result = Validator.Check(invoice, posting);

        result.ModelErrors.Count.ShouldBe(invoice.Lines.Count);
        result.ModelErrors.ShouldAllBe(b => b.Contains("402-09") && b.Contains("nieaktywne") && b.Contains("402-01"));
        Routing.Resolve(posting, result).Outcome.ShouldBe(InvoiceOutcome.Queued);
    }

    [Fact]
    public void Nonexistent_account_is_error()
    {
        var invoice = TestData.Invoice("FA/2026/11/0171");

        Validator.Check(invoice, TestData.Posting(invoice, "999-99", "IT")).ModelErrors
            .ShouldContain(b => b.Contains("999-99") && b.Contains("nie istnieje"));
    }

    [Theory]
    [InlineData("MARKETING-2025", "nieaktywne")]
    [InlineData("KOSMOS", "nie istnieje")]
    [InlineData("", "wymagane")]
    public void Inactive_nonexistent_or_empty_Mpk_for_account_requiring_MPK_is_error(string mpk, string fragment)
    {
        var invoice = TestData.Invoice("FA/2026/11/0171");

        Validator.Check(invoice, TestData.Posting(invoice, "402-01", mpk)).ModelErrors
            .ShouldContain(b => b.Contains("MPK") && b.Contains(fragment));
    }

    [Fact]
    public void Account_without_required_MPK_accepts_empty_MPK()
    {
        var invoice = TestData.Invoice("FA/2026/11/0147");
        var posting = Valid0147(invoice);
        posting = posting with { Lines = [.. posting.Lines.Select(p => p.LineNumber == 1 ? p with { Mpk = "" } : p)] };

        Validator.Check(invoice, posting).IsValid.ShouldBeTrue();
    }

    [Fact]
    public void Provided_MPK_is_checked_even_when_account_does_not_require_it()
    {
        var invoice = TestData.Invoice("FA/2026/11/0147");
        var posting = Valid0147(invoice);
        posting = posting with { Lines = [.. posting.Lines.Select(p => p.LineNumber == 1 ? p with { Mpk = "MARKETING-2025" } : p)] };

        Validator.Check(invoice, posting).ModelErrors.ShouldContain(b => b.Contains("wiersz 1") && b.Contains("MARKETING-2025") && b.Contains("nieaktywne"));
    }

    [Fact]
    public void Missing_duplicated_and_extra_lines_are_errors()
    {
        var invoice = TestData.Invoice("FA/2026/11/0147");
        var valid = Valid0147(invoice);

        var missing = valid with { Lines = [.. valid.Lines.Where(p => p.LineNumber != 2)] };
        var duplicated = valid with { Lines = [.. valid.Lines, valid.Lines[0]] };
        var extra = valid with { Lines = [.. valid.Lines, valid.Lines[0] with { LineNumber = 4 }] };

        Validator.Check(invoice, missing).ModelErrors.ShouldContain(b => b.Contains("wiersz 2") && b.Contains("brak"));
        Validator.Check(invoice, duplicated).ModelErrors.ShouldContain(b => b.Contains("wiersz 1") && b.Contains("więcej niż jedną"));
        Validator.Check(invoice, extra).ModelErrors.ShouldContain(b => b.Contains("wiersz 4") && b.Contains("nie istnieje"));
    }

    [Fact]
    public void Line_net_amount_must_equal_P_11()
    {
        var invoice = TestData.Invoice("FA/2026/11/0147");
        var valid = Valid0147(invoice);
        var wrong = valid with { Lines = [.. valid.Lines.Select(p => p.LineNumber == 2 ? p with { NetAmount = 7000m } : p)] };

        var result = Validator.Check(invoice, wrong);

        result.ModelErrors.ShouldContain(b => b.Contains("wiersz 2") && b.Contains("7500.00") && b.Contains("7000.00"));
    }

    [Fact]
    public void Equipment_above_10000_on_cost_account_is_error_and_below_on_fixed_assets_too()
    {
        var invoice = TestData.Invoice("FA/2026/11/0147");
        var valid = Valid0147(invoice);

        var laptopAsCost = valid with { Lines = [.. valid.Lines.Select(p => p.LineNumber == 1 ? p with { Account = "401-03" } : p)] };
        var subscriptionAsFixedAsset = valid with { Lines = [.. valid.Lines.Select(p => p.LineNumber == 2 ? p with { Account = "010-04" } : p)] };

        Validator.Check(invoice, laptopAsCost).ModelErrors.ShouldContain(b => b.Contains("wiersz 1") && b.Contains("010-04"));
        Validator.Check(invoice, subscriptionAsFixedAsset).ModelErrors.ShouldContain(b => b.Contains("wiersz 2") && b.Contains("10000"));
    }

    [Fact]
    public void Service_priced_above_threshold_is_not_fixed_asset()
    {
        var invoice = TestData.Invoice("FA/2026/11/0147");
        var lines = invoice.Lines.Select(w => w.Number == 2 ? w with { UnitNetPrice = 15000m, NetValue = 15000m } : w).ToList();
        var expensive = invoice with { Lines = lines, NetTotal = lines.Sum(w => w.NetValue) };

        Validator.Check(expensive, Valid0147(expensive)).ModelErrors.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(-0.1)]
    [InlineData(1.01)]
    public void Confidence_outside_0_1_range_is_error(double confidence)
    {
        var invoice = TestData.Invoice("FA/2026/11/0147");

        Validator.Check(invoice, Valid0147(invoice) with { Confidence = (decimal)confidence }).ModelErrors
            .ShouldContain(b => b.Contains("Pewność"));
    }

    [Fact]
    public void Sum_mismatch_is_data_error_not_model_error()
    {
        var invoice = TestData.Invoice("FA/2026/11/0163");
        var posting = TestData.Posting(invoice, "401-02", "ADMIN");

        var result = Validator.Check(invoice, posting);

        result.ModelErrors.ShouldBeEmpty();
        result.DataErrors.ShouldHaveSingleItem().ShouldContain("niezgodność sum na fakturze");
        result.IsValid.ShouldBeFalse();
        Routing.Resolve(posting, result).Outcome.ShouldBe(InvoiceOutcome.Queued);
    }

    [Fact]
    public void Sum_tolerance_is_one_grosz()
    {
        var invoice = TestData.Invoice("FA/2026/11/0147");
        var valid = Valid0147(invoice);

        Validator.Check(invoice with { NetTotal = invoice.NetTotal + 0.01m }, valid).DataErrors.ShouldBeEmpty();
        Validator.Check(invoice with { NetTotal = invoice.NetTotal + 0.02m }, valid).DataErrors.ShouldNotBeEmpty();
    }
}
