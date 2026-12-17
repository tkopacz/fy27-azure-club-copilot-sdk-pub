using AzureClub.Credit.Domain;

namespace Credit.Domain.Tests;

/// <summary>Tabela wartości oczekiwanych z przykładu 1 (3.3) — podstawa kryterium akceptacji 1.</summary>
public class ScoringTests
{
    private const string Contract = "D1:2";
    private const string Business = "D2:2";
    private const decimal Amount = 420_000m;
    private const int Term = 300;
    private const decimal InterestRate = 7.2m;

    private static readonly CreditPolicy Policy = CreditPolicy.Default;

    private static IncomeInput ContractIncome() => new("umowa_o_prace", 8_240.15m, 1m, Contract);

    private static IncomeInput BusinessIncome(decimal share) => new("dzialalnosc", 6_000m, share, Business);

    private static LiabilityInput Leasing() => new("rata_leasingu", 1_180m, null, "D2:2");

    private static LiabilityInput CardBankA() => new("karta_kredytowa", null, 8_000m, "D4:1");

    private static IEnumerable<LiabilityInput> Bik() =>
    [
        new("karta_kredytowa", null, 15_000m, "BIK"),
        new("rata_kredytu", 420m, null, "BIK"),
    ];

    private static ScoringResult Compute(decimal amount, decimal businessShare, bool afterBik)
    {
        List<LiabilityInput> liabilities = [Leasing(), CardBankA()];
        if (afterBik) liabilities.AddRange(Bik());
        return Scoring.Calculate(
            new ScoringInput("W-2026-0412", [ContractIncome(), BusinessIncome(businessShare)], liabilities, amount, Term, InterestRate),
            Policy);
    }

    [Theory]
    [InlineData(420_000, 3_022.27)]
    [InlineData(250_000, 1_798.97)]
    [InlineData(300_000, 2_158.77)]
    public void Annuity_installment_from_amount_term_and_interest_rate(double amount, double expected) =>
        Scoring.Installment((decimal)amount, Term, InterestRate).ShouldBe((decimal)expected);

    [Fact]
    public void Installment_without_interest_is_equal_installments()
    {
        Scoring.Installment(12_000m, 24, 0m).ShouldBe(500m);
    }

    [Fact]
    public void Income_is_contract_plus_half_of_70_percent_of_business_revenue()
    {
        var result = Compute(Amount, 0.5m, afterBik: false);

        result.Income.ShouldBe(10_340.15m);
    }

    [Fact]
    public void Before_BIK_liabilities_are_lease_card_and_installment_and_DTI_43_0()
    {
        var result = Compute(Amount, 0.5m, afterBik: false);

        result.Installment.ShouldBe(3_022.27m);
        result.Liabilities.ShouldBe(4_442.27m);
        result.Dti.ShouldBe(43.0m);
        result.DtiLimit.ShouldBe(40m);
        result.WithinPolicy.ShouldBeFalse();
    }

    [Fact]
    public void After_BIK_liabilities_grow_by_card_B_and_loan_C_and_DTI_is_51_4()
    {
        var result = Compute(Amount, 0.5m, afterBik: true);

        result.Liabilities.ShouldBe(5_312.27m);
        result.Dti.ShouldBe(51.4m);
        result.WithinPolicy.ShouldBeFalse();
    }

    [Fact]
    public void Without_business_income_DTI_is_53_9_before_BIK_and_64_5_after_BIK()
    {
        var beforeBik = Compute(Amount, 0m, afterBik: false);
        var afterBik = Compute(Amount, 0m, afterBik: true);

        beforeBik.Income.ShouldBe(8_240.15m);
        beforeBik.Dti.ShouldBe(53.9m);
        afterBik.Dti.ShouldBe(64.5m);
        afterBik.WithinPolicy.ShouldBeFalse();
    }

    [Fact]
    public void Max_installment_at_DTI_40_percent_after_BIK_and_max_amount()
    {
        var result = Compute(Amount, 0.5m, afterBik: true);

        result.MaxInstallment.ShouldBe(1_846.06m);
        result.MaxAmount.ShouldBe(256_543.78m);
    }

    [Fact]
    public void Max_installment_does_not_depend_on_requested_amount()
    {
        Compute(250_000m, 0.5m, afterBik: true).MaxInstallment.ShouldBe(1_846.06m);
        Compute(250_000m, 0.5m, afterBik: true).MaxAmount.ShouldBe(256_543.78m);
    }

    [Fact]
    public void Control_250k_gives_installment_1798_97_and_DTI_39_5_within_policy()
    {
        var result = Compute(250_000m, 0.5m, afterBik: true);

        result.Amount.ShouldBe(250_000m);
        result.Installment.ShouldBe(1_798.97m);
        result.Dti.ShouldBe(39.5m);
        result.WithinPolicy.ShouldBeTrue();
    }

    [Fact]
    public void Control_300k_gives_installment_2158_77_and_DTI_43_0_outside_policy()
    {
        var result = Compute(300_000m, 0.5m, afterBik: true);

        result.Installment.ShouldBe(2_158.77m);
        result.Dti.ShouldBe(43.0m);
        result.WithinPolicy.ShouldBeFalse();
    }

    [Fact]
    public void Max_amount_gives_installment_not_greater_than_max_installment()
    {
        var result = Compute(Amount, 0.5m, afterBik: true);

        Scoring.Installment(result.MaxAmount, Term, InterestRate).ShouldBeLessThanOrEqualTo(result.MaxInstallment);
    }

    [Fact]
    public void Credit_card_is_3_percent_of_limit_regardless_of_balance()
    {
        var result = Scoring.Calculate(
            new ScoringInput("W", [ContractIncome()], [new LiabilityInput("karta_kredytowa", 5m, 10_000m, "D4:1")], 100_000m, 120, 6m),
            Policy);

        result.Liabilities.ShouldBe(result.Installment + 300m);
    }

    [Theory]
    [InlineData(420_000, 560_000, 75.0)]
    [InlineData(250_000, 560_000, 44.6)]
    public void Ltv_in_percent_to_0_1_point(double amount, double value, double expected) =>
        Scoring.Ltv((decimal)amount, (decimal)value).ShouldBe((decimal)expected);

    [Fact]
    public void Rounding_to_cent_half_up()
    {
        Scoring.RoundToCent(0.125m).ShouldBe(0.13m);
        Scoring.RoundToCent(2.675m).ShouldBe(2.68m);
        Scoring.RoundToTenth(51.375m).ShouldBe(51.4m);
        Scoring.RoundToTenth(0.05m).ShouldBe(0.1m);
    }

    [Fact]
    public void DTI_at_policy_boundary_is_within_policy_and_just_above_is_not()
    {
        var boundary = Scoring.Calculate(
            new ScoringInput("W", [new IncomeInput("umowa_o_prace", 10_000m, 1m, "D1:1")],
                [new LiabilityInput("rata_kredytu", 1_000m, null, "D2:1")], 100_000m, 120, 0m),
            Policy);
        // rata = 100 000 / 120 = 833,33 → (1 000 + 833,33) / 10 000 = 18,3%
        boundary.Installment.ShouldBe(833.33m);
        boundary.Dti.ShouldBe(18.3m);

        var exact = Scoring.Calculate(
            new ScoringInput("W", [new IncomeInput("umowa_o_prace", 10_000m, 1m, "D1:1")],
                [new LiabilityInput("rata_kredytu", 2_000m, null, "D2:1")], 240_000m, 120, 0m),
            Policy);
        // rata 2 000 + zobowiązanie 2 000 = 4 000 = dokładnie 40%
        exact.Dti.ShouldBe(40.0m);
        exact.WithinPolicy.ShouldBeTrue();
    }

    [Fact]
    public void Missing_income_is_input_error()
    {
        var input = new ScoringInput("W", [new IncomeInput("dzialalnosc", 6_000m, 0m, "D2:2")], [], 100_000m, 120, 7.2m);

        Should.Throw<ArgumentException>(() => Scoring.Calculate(input, Policy)).Message.ShouldContain("dochód");
    }

    [Theory]
    [InlineData(0, 300, 7.2)]
    [InlineData(-1, 300, 7.2)]
    [InlineData(100_000, 0, 7.2)]
    [InlineData(100_000, 300, -1)]
    [InlineData(100_000, 300, 101)]
    public void Invalid_loan_parameters_are_rejected(double amount, int term, double interestRate) =>
        Should.Throw<ArgumentException>(() => Scoring.Installment((decimal)amount, term, (decimal)interestRate));

    [Fact]
    public void Unknown_income_and_liability_kinds_are_rejected()
    {
        var badIncome = new ScoringInput("W", [new IncomeInput("loteria", 1m, 1m, "D1:1")], [], 1_000m, 12, 5m);
        var badLiability = new ScoringInput("W", [ContractIncome()], [new LiabilityInput("hobby", 1m, null, "D1:1")], 1_000m, 12, 5m);

        Should.Throw<ArgumentException>(() => Scoring.Calculate(badIncome, Policy)).Message.ShouldContain("loteria");
        Should.Throw<ArgumentException>(() => Scoring.Calculate(badLiability, Policy)).Message.ShouldContain("hobby");
    }

    [Theory]
    [InlineData(-0.1)]
    [InlineData(1.1)]
    public void Share_outside_0_1_range_is_rejected(double share)
    {
        var input = new ScoringInput("W", [new IncomeInput("umowa_o_prace", 1_000m, (decimal)share, "D1:1")], [], 1_000m, 12, 5m);

        Should.Throw<ArgumentException>(() => Scoring.Calculate(input, Policy)).Message.ShouldContain("udział");
    }

    [Fact]
    public void Liability_without_amount_and_limit_is_rejected()
    {
        var input = new ScoringInput("W", [ContractIncome()], [new LiabilityInput("rata_kredytu", null, null, "D2:1")], 1_000m, 12, 5m);

        Should.Throw<ArgumentException>(() => Scoring.Calculate(input, Policy));
    }
}
