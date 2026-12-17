namespace Contoso.Shop.Payments;

public sealed class PaymentStore
{
    public const decimal MaxAmount = 12000m;

    private static readonly string[] Methods = ["karta", "blik", "przelew"];

    private readonly Dictionary<Guid, Payment> _payments = [];
    private readonly Lock _lock = new();

    /// <returns>Opis błędu walidacji albo null, gdy żądanie jest poprawne.</returns>
    public static string? Validate(NewPayment payment)
    {
        if (string.IsNullOrWhiteSpace(payment.OrderNumber))
            return "Brak numeru zamówienia.";
        if (payment.Amount <= 0 || payment.Amount > MaxAmount)
            return $"Kwota musi być dodatnia i nie większa niż {MaxAmount}.";
        if (payment.Currency != "PLN")
            return "Obsługiwana jest wyłącznie waluta PLN.";
        if (!Methods.Contains(payment.Method))
            return "Nieznana metoda płatności.";
        return null;
    }

    public Payment Register(NewPayment newPayment)
    {
        var status = newPayment.Method == "przelew" ? "oczekuje" : "zaksiegowana";
        var payment = new Payment(Guid.NewGuid(), newPayment.OrderNumber, newPayment.Amount, newPayment.Currency, newPayment.Method, status);
        lock (_lock)
        {
            _payments[payment.Id] = payment;
        }
        return payment;
    }

    public Payment? Get(Guid id)
    {
        lock (_lock)
        {
            return _payments.GetValueOrDefault(id);
        }
    }
}