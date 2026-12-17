using System.Text.Json.Serialization;

namespace Contoso.Shop.Payments;

// Klucze JSON zostają po polsku: to kontrakt API usługi.
public sealed record NewPayment(
    [property: JsonPropertyName("numerZamowienia")] string OrderNumber,
    [property: JsonPropertyName("kwota")] decimal Amount,
    [property: JsonPropertyName("waluta")] string Currency,
    [property: JsonPropertyName("metoda")] string Method);

public sealed record Payment(
    Guid Id,
    [property: JsonPropertyName("numerZamowienia")] string OrderNumber,
    [property: JsonPropertyName("kwota")] decimal Amount,
    [property: JsonPropertyName("waluta")] string Currency,
    [property: JsonPropertyName("metoda")] string Method,
    string Status);