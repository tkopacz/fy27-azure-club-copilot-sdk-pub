using System.Text.Json.Serialization;

namespace Contoso.Shop.Orders;

// Klucze JSON zostają po polsku: to kontrakt API usługi.
public sealed record OrderItem(
    [property: JsonPropertyName("produktId")] int ProductId,
    [property: JsonPropertyName("ilosc")] int Quantity,
    [property: JsonPropertyName("cena")] decimal Price);

public sealed record NewOrder(
    [property: JsonPropertyName("klientId")] string CustomerId,
    [property: JsonPropertyName("pozycje")] IReadOnlyList<OrderItem> Items);

public sealed record Order(
    [property: JsonPropertyName("numer")] string Number,
    [property: JsonPropertyName("klientId")] string CustomerId,
    [property: JsonPropertyName("pozycje")] IReadOnlyList<OrderItem> Items,
    [property: JsonPropertyName("suma")] decimal Total,
    [property: JsonPropertyName("utworzoneUtc")] DateTimeOffset CreatedUtc);