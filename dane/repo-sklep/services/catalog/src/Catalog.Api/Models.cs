using System.Text.Json.Serialization;

namespace Contoso.Shop.Catalog;

// Klucze JSON zostają po polsku: to kontrakt API usługi.
public sealed record Product(
    int Id,
    [property: JsonPropertyName("nazwa")] string Name,
    [property: JsonPropertyName("kategoria")] string Category,
    [property: JsonPropertyName("cena")] decimal Price,
    [property: JsonPropertyName("stan")] int Stock);