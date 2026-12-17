using System.Text.Json.Serialization;

namespace P2.Ksef;

/// <remarks>Serializowany w <c>dekretacje.jsonl</c> (pole <c>sprzedawca</c>).</remarks>
public sealed record Party(string Nip, [property: JsonPropertyName("nazwa")] string Name);

public sealed record InvoiceLine(int Number, string Name, string Unit, decimal Quantity, decimal UnitNetPrice, decimal NetValue, decimal VatRate);

/// <summary>Faktura zakupowa z KSeF w kształcie FA(3) — podzbiór pól potrzebny do dekretacji.</summary>
public sealed record Invoice(
    string Number,
    DateOnly IssueDate,
    DateTimeOffset CreatedAt,
    Party Seller,
    Party Buyer,
    string Currency,
    decimal NetTotal,
    decimal Vat,
    decimal Gross,
    IReadOnlyList<InvoiceLine> Lines);
