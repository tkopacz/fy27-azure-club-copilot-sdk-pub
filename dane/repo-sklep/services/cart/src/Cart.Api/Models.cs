using System.Text.Json.Serialization;

namespace Contoso.Shop.Cart;

// Klucze JSON zostają po polsku: to kontrakt API usługi.
public sealed record CartItem(
    [property: JsonPropertyName("produktId")] int ProductId,
    [property: JsonPropertyName("ilosc")] int Quantity);

public sealed record Cart(
    Guid Id,
    [property: JsonPropertyName("pozycje")] IReadOnlyList<CartItem> Items);

public sealed record AddItemRequest(
    [property: JsonPropertyName("produktId")] int ProductId,
    [property: JsonPropertyName("ilosc")] int Quantity);