using System.Text.Json;
using System.Text.Json.Serialization;
using AzureClub.Shared;

namespace AzureClub.Tickets.Data;

public sealed record Customer(
    string Id,
    [property: JsonPropertyName("imie")] string FirstName,
    [property: JsonPropertyName("nazwisko")] string LastName,
    string Email,
    [property: JsonPropertyName("telefon")] string Phone,
    string Tenant);

public sealed record Order(
    int Id,
    [property: JsonPropertyName("klientId")] string CustomerId,
    [property: JsonPropertyName("opis")] string Description,
    string Status,
    [property: JsonPropertyName("dataZamowienia")] string OrderDate,
    [property: JsonPropertyName("dataDostawy")] string? DeliveryDate,
    [property: JsonPropertyName("kwota")] decimal Amount,
    [property: JsonPropertyName("kurier")] string Courier,
    [property: JsonPropertyName("uwagi")] string? Notes);

public sealed record KbArticle(
    string Id,
    [property: JsonPropertyName("tytul")] string Title,
    [property: JsonPropertyName("tresc")] string Content,
    [property: JsonPropertyName("slowaKluczowe")] string[] Keywords);

public sealed record Consultant(
    string Id,
    [property: JsonPropertyName("nazwa")] string Name,
    [property: JsonPropertyName("rola")] string Role,
    [property: JsonPropertyName("tokenAhp")] string AhpToken);

/// <summary>Dane sklepu Contoso z <c>dane/zgloszenia/</c> (zestaw z generatora): klienci, zamówienia, baza wiedzy i konsultanci.</summary>
public sealed class ShopData
{
    private ShopData(IReadOnlyList<Customer> customers, IReadOnlyList<Order> orders, IReadOnlyList<KbArticle> knowledgeBase, IReadOnlyList<Consultant> consultants)
    {
        Customers = customers;
        Orders = orders;
        KnowledgeBase = knowledgeBase;
        Consultants = consultants;
    }

    public IReadOnlyList<Customer> Customers { get; }
    public IReadOnlyList<Order> Orders { get; }
    public IReadOnlyList<KbArticle> KnowledgeBase { get; }
    public IReadOnlyList<Consultant> Consultants { get; }

    public static ShopData Load(string? directory = null)
    {
        directory ??= Repo.Data("zgloszenia");
        return new ShopData(
            Read<Customer>(directory, "klienci.json"),
            Read<Order>(directory, "zamowienia.json"),
            Read<KbArticle>(directory, "baza-wiedzy.json"),
            Read<Consultant>(directory, "konsultanci.json"));
    }

    private static List<T> Read<T>(string directory, string file) =>
        JsonSerializer.Deserialize<List<T>>(File.ReadAllText(Path.Combine(directory, file)), Json.Options)
        ?? throw new InvalidDataException($"Pusty plik danych: {file}");
}
