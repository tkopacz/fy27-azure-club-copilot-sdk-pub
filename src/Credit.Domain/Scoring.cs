namespace AzureClub.Credit.Domain;

/// <summary>
/// Obliczenia kredytowe: wyłącznie <see cref="decimal"/>, kwoty do grosza, wskaźniki do 0,1 punktu procentowego,
/// zaokrąglenie <see cref="MidpointRounding.AwayFromZero"/>. Model nigdy nie liczy: przekazuje fakty, wynik pochodzi stąd.
/// </summary>
public static class Scoring
{
    private const decimal MaxInterestRate = 100m;

    public static decimal RoundToCent(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    public static decimal RoundToTenth(decimal value) => Math.Round(value, 1, MidpointRounding.AwayFromZero);

    /// <summary>Rata annuitetowa: K·r / (1 − (1 + r)^−n), r = oprocentowanie roczne / 12; <paramref name="interestRatePercent"/> w procentach (7,2 = 7,2%).</summary>
    public static decimal Installment(decimal amount, int termMonths, decimal interestRatePercent)
    {
        CheckLoan(amount, termMonths, interestRatePercent);
        if (interestRatePercent == 0m) return RoundToCent(amount / termMonths);

        var r = interestRatePercent / 100m / 12m;
        return RoundToCent(amount * r / (1m - 1m / Power(1m + r, termMonths)));
    }

    /// <summary>Największa kwota kredytu, dla której rata annuitetowa nie przekracza <paramref name="maxInstallment"/> (do grosza).</summary>
    public static decimal MaxAmount(decimal maxInstallment, int termMonths, decimal interestRatePercent)
    {
        CheckLoan(1m, termMonths, interestRatePercent);
        if (maxInstallment <= 0m) return 0m;
        if (interestRatePercent == 0m) return RoundToCent(maxInstallment * termMonths);

        var r = interestRatePercent / 100m / 12m;
        return RoundToCent(maxInstallment * (1m - 1m / Power(1m + r, termMonths)) / r);
    }

    /// <summary>LTV w punktach procentowych, do 0,1 pp (kredyt 420 000 zł przy wartości 560 000 zł → 75,0).</summary>
    public static decimal Ltv(decimal amount, decimal propertyValue)
    {
        if (amount < 0m) throw new ArgumentOutOfRangeException(nameof(amount), "kwota nie może być ujemna");
        if (propertyValue <= 0m) throw new ArgumentOutOfRangeException(nameof(propertyValue), "wartość nieruchomości musi być dodatnia");
        return RoundToTenth(amount / propertyValue * 100m);
    }

    /// <summary>Dochód miesięczny netto według polityki: Σ kwota × (70% dla działalności) × udział decyzji analityka.</summary>
    public static decimal Income(IEnumerable<IncomeInput> incomes, CreditPolicy policy)
    {
        var sum = 0m;
        foreach (var income in incomes)
        {
            if (income.Kind is not (IncomeKind.EmploymentContract or IncomeKind.Business))
                throw new ArgumentException($"nieznany rodzaj dochodu „{income.Kind}” (dozwolone: {string.Join(", ", IncomeKind.All)})");
            if (income.Amount < 0m)
                throw new ArgumentException($"kwota dochodu „{income.Kind}” nie może być ujemna");
            if (income.Share is < 0m or > 1m)
                throw new ArgumentException($"udział dochodu „{income.Kind}” musi mieścić się w przedziale 0–1 (podano {income.Share})");

            var policyShare = income.Kind == IncomeKind.Business ? policy.BusinessIncomeShare : 1m;
            sum += income.Amount * policyShare * income.Share;
        }
        return RoundToCent(sum);
    }

    /// <summary>Miesięczne obciążenie istniejącymi zobowiązaniami (bez raty nowego kredytu): raty w całości, karta kredytowa 3% limitu.</summary>
    public static decimal Liabilities(IEnumerable<LiabilityInput> liabilities, CreditPolicy policy)
    {
        var sum = 0m;
        foreach (var liability in liabilities)
        {
            switch (liability.Kind)
            {
                case LiabilityKind.LoanInstallment or LiabilityKind.LeaseInstallment:
                    sum += liability.Amount
                        ?? throw new ArgumentException($"zobowiązanie „{liability.Kind}” wymaga kwoty raty");
                    break;
                case LiabilityKind.CreditCard:
                    sum += policy.CardLimitPercent * (liability.Limit
                        ?? throw new ArgumentException("karta kredytowa wymaga limitu"));
                    break;
                default:
                    throw new ArgumentException($"nieznany rodzaj zobowiązania „{liability.Kind}” (dozwolone: {string.Join(", ", LiabilityKind.All)})");
            }
        }
        return RoundToCent(sum);
    }

    public static ScoringResult Calculate(ScoringInput input, CreditPolicy policy)
    {
        var installment = Installment(input.Amount, input.TermMonths, input.InterestRate);
        var income = Income(input.Incomes, policy);
        if (income <= 0m)
            throw new ArgumentException("łączny dochód uwzględniony w scoringu musi być dodatni");

        var existing = Liabilities(input.Liabilities, policy);
        var charges = existing + installment;
        var exactDti = charges / income * 100m;
        var maxInstallment = Math.Max(0m, RoundToCent(policy.DtiLimitPercent / 100m * income - existing));

        return new ScoringResult(
            Amount: input.Amount,
            Installment: installment,
            Income: income,
            Liabilities: charges,
            Dti: RoundToTenth(exactDti),
            DtiLimit: policy.DtiLimitPercent,
            WithinPolicy: exactDti <= policy.DtiLimitPercent,
            MaxInstallment: maxInstallment,
            MaxAmount: MaxAmount(maxInstallment, input.TermMonths, input.InterestRate));
    }

    private static void CheckLoan(decimal amount, int termMonths, decimal interestRatePercent)
    {
        if (amount <= 0m) throw new ArgumentException("kwota kredytu musi być dodatnia");
        if (termMonths <= 0) throw new ArgumentException("okres kredytu musi być dodatni (liczba miesięcy)");
        if (interestRatePercent is < 0m or > MaxInterestRate)
            throw new ArgumentException($"oprocentowanie roczne w procentach musi mieścić się w przedziale 0–{MaxInterestRate} (np. 7,2 dla 7,2%)");
    }

    // Potęgowanie przez podnoszenie do kwadratu: bez konwersji na double, dokładność decimal.
    private static decimal Power(decimal baseValue, int exponent)
    {
        var result = 1m;
        var factor = baseValue;
        for (var n = exponent; n > 0; n >>= 1)
        {
            if ((n & 1) == 1) result *= factor;
            if (n > 1) factor *= factor;
        }
        return result;
    }
}
