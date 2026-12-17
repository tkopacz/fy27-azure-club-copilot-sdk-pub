using AzureClub.Credit.Domain;

namespace Credit.Domain.Tests;

public class CreditPolicyTests
{
    [Fact]
    public void Default_policy_has_parameters_from_example()
    {
        var policy = CreditPolicy.Default;

        policy.DtiLimitPercent.ShouldBe(40m);
        policy.LtvLimitPercent.ShouldBe(80m);
        policy.AnalystDecisionLimit.ShouldBe(300_000m);
        policy.BusinessIncomeShare.ShouldBe(0.70m);
        policy.ShortBusinessIncomeShare.ShouldBe(0.50m);
        policy.MinBusinessMonths.ShouldBe(12);
        policy.CardLimitPercent.ShouldBe(0.03m);
    }

    [Fact]
    public void Policy_loads_from_json()
    {
        const string json = """
            { "limitDtiProc": 35, "limitLtvProc": 70, "limitDecyzyjnyAnalityka": 200000,
              "udzialDochoduDzialalnosci": 0.6, "udzialDzialalnosciKrotszejNizMinimum": 0.4,
              "minMiesiecyDzialalnosci": 6, "procentLimituKarty": 0.05 }
            """;

        var policy = CreditPolicy.FromJson(json);

        policy.DtiLimitPercent.ShouldBe(35m);
        policy.BusinessIncomeShare.ShouldBe(0.6m);
        policy.MinBusinessMonths.ShouldBe(6);
        policy.CardLimitPercent.ShouldBe(0.05m);
    }

    [Fact]
    public void Missing_json_fields_have_default_values()
    {
        var policy = CreditPolicy.FromJson("""{ "limitDtiProc": 35 }""");

        policy.DtiLimitPercent.ShouldBe(35m);
        policy.LtvLimitPercent.ShouldBe(80m);
    }

    [Fact]
    public void Policy_DTI_limit_affects_within_policy_assessment()
    {
        var input = new ScoringInput("W", [new IncomeInput("umowa_o_prace", 10_000m, 1m, "D1:1")], [], 240_000m, 120, 0m);

        Scoring.Calculate(input, CreditPolicy.Default).WithinPolicy.ShouldBeTrue(); // 20%
        Scoring.Calculate(input, CreditPolicy.Default with { DtiLimitPercent = 15m }).WithinPolicy.ShouldBeFalse();
    }

    [Fact]
    public void Business_income_share_comes_from_policy()
    {
        var input = new ScoringInput("W",
            [new IncomeInput("umowa_o_prace", 1_000m, 1m, "D1:1"), new IncomeInput("dzialalnosc", 1_000m, 1m, "D2:1")],
            [], 1_000m, 12, 0m);

        Scoring.Calculate(input, CreditPolicy.Default).Income.ShouldBe(1_700m);
        Scoring.Calculate(input, CreditPolicy.Default with { BusinessIncomeShare = 0.5m }).Income.ShouldBe(1_500m);
    }
}
