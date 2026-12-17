using System.Text.Encodings.Web;
using System.Text.Json;
using AzureClub.Shared;

namespace AzureClub.Generator;

/// <summary>Zestaw danych przykładu dodatkowego (reklamacje R-0001…R-0020, CRM testowy).</summary>
public static class ComplaintsData
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static void Generate(GeneratorContext context)
    {
        var random = context.NewRandom("reklamacje");
        var customers = CreateCustomers(random);

        foreach (var complaint in ComplaintsContent.All)
            context.Write($"reklamacje/R-{complaint.Number:0000}.txt", Message(complaint, customers[complaint.Customer]));

        context.Write("reklamacje/crm.json", Crm(customers));
        context.Write("reklamacje/oczekiwane.json", Expected());
        Console.WriteLine($"  {ComplaintsContent.All.Length} reklamacji, CRM testowy ({customers.Values.Count(k => k.Pesel is not null)} klientów z PESEL)");
    }

    private static Dictionary<string, ComplaintCustomer> CreateCustomers(Random random)
    {
        // Przykłady z sekcji 2.6 stoją przy głównych bohaterach, reszta pochodzi z generatora z ziarnem.
        var jan = new ComplaintCustomer("K-1001", "Jan Przykładowy", "Jan Przykładowy", "50412300014", null,
            "PL94000000001234567890123456", SyntheticData.Phone(random), SyntheticData.Email("Jan", "Przykładowy"),
            ["Konto osobiste Contoso Plus", "Karta debetowa Visa", "Kredyt gotówkowy 30 000 zł"],
            "Weryfikacja telefoniczna 2026-09-14: klient potwierdził tożsamość (PESEL 50412300014), wycofał zgodę marketingową. Preferuje kontakt telefoniczny.");
        var anna = new ComplaintCustomer("K-1002", "Anna Testowa", "Anna Testowa", "87470400251", null,
            SyntheticData.Iban(random), SyntheticData.Phone(random), SyntheticData.Email("Anna", "Testowa"),
            ["Konto osobiste Contoso Plus", "Karta kredytowa Mastercard Gold", "Kredyt hipoteczny 420 000 zł"],
            "Klientka od 2019 roku. Druga transza kredytu hipotecznego oczekuje na komplet dokumentów od dewelopera.");
        var piotr = new ComplaintCustomer("K-1003", "Piotr Próbny", "Piotr Próbny", SyntheticData.Pesel(random), null,
            SyntheticData.Iban(random), SyntheticData.Phone(random), SyntheticData.Email("Piotr", "Próbny"),
            ["Konto osobiste Contoso Start", "Kredyt gotówkowy 18 000 zł"],
            "Promocja „Konto bez opłat” aktywna do 2027-01-31. Kontakt wyłącznie przez bankowość internetową.");
        var fabrikam = new ComplaintCustomer("K-2001", "Fabrikam sp. z o.o.", "Anna Testowa (Fabrikam sp. z o.o.)", null, "0001234562",
            SyntheticData.Iban(random), SyntheticData.Phone(random), SyntheticData.Email("biuro", "fabrikam"), [], "");
        var northwind = new ComplaintCustomer("K-2002", "Northwind Logistyka", "Piotr Próbny (Northwind Logistyka)", null, "0004213371",
            SyntheticData.Iban(random), SyntheticData.Phone(random), SyntheticData.Email("dyspozytor", "northwind"), [], "");

        var all = new Dictionary<string, ComplaintCustomer>
        {
            ["jan"] = jan, ["anna"] = anna, ["piotr"] = piotr, ["fabrikam"] = fabrikam, ["northwind"] = northwind,
        };
        foreach (var customer in all.Values) customer.Validate();
        return all;
    }

    private static string Message(Complaint complaint, ComplaintCustomer customer)
    {
        var body = complaint.Body;
        if (body.Contains("{pesel}", StringComparison.Ordinal))
            body = body.Replace("{pesel}", customer.Pesel ?? throw new InvalidOperationException($"R-{complaint.Number:0000}: klient bez PESEL"), StringComparison.Ordinal);
        body = body
            .Replace("{ibanzwarty}", customer.Iban, StringComparison.Ordinal)
            .Replace("{iban}", GroupIban(customer.Iban), StringComparison.Ordinal)
            .Replace("{tel}", customer.Phone, StringComparison.Ordinal)
            .Replace("{nipmyslniki}", customer.Nip is { } n ? $"{n[..3]}-{n[3..6]}-{n[6..8]}-{n[8..]}" : "", StringComparison.Ordinal)
            .Replace("{nip}", customer.Nip ?? "", StringComparison.Ordinal);
        if (body.Contains('{', StringComparison.Ordinal))
            throw new InvalidOperationException($"R-{complaint.Number:0000}: nieobsłużony znacznik w treści");

        return $"Od: {customer.Signature} <{customer.Email}>\nDo: Contoso Bank S.A., Dział Reklamacji\nData: {complaint.Date}\nTemat: {complaint.Subject}\n\n{body}\n";
    }

    private static string Crm(Dictionary<string, ComplaintCustomer> customers) =>
        JsonSerializer.Serialize(new
        {
            opis = "CRM testowy (dane fikcyjne według sekcji 2.6): klienci wyszukiwani po PESEL.",
            klienci = customers.Values
                .Where(k => k.Pesel is not null)
                .Select(k => new { pesel = k.Pesel, klientId = k.Id, produkty = k.Products, notatka = k.Note }),
        }, JsonOptions) + "\n";

    private static string Expected() =>
        JsonSerializer.Serialize(
            ComplaintsContent.All.Select(z => new
            {
                plik = $"R-{z.Number:0000}.txt",
                kategoria = z.Category,
                priorytet = z.Priority,
            }),
            JsonOptions) + "\n";

    private static string GroupIban(string iban) =>
        string.Join(' ', Enumerable.Range(0, 7).Select(i => i == 0 ? iban[..4] : iban.Substring(4 + (i - 1) * 4, 4)));

    private sealed record ComplaintCustomer(
        string Id,
        string Name,
        string Signature,
        string? Pesel,
        string? Nip,
        string Iban,
        string Phone,
        string Email,
        string[] Products,
        string Note)
    {
        public void Validate()
        {
            if (Pesel is not null && !SyntheticData.IsValidPesel(Pesel)) throw new InvalidOperationException($"{Name}: PESEL niepoprawny");
            if (Nip is not null && !SyntheticData.IsValidNip(Nip)) throw new InvalidOperationException($"{Name}: NIP niepoprawny");
            if (!SyntheticData.IsValidPolishIban(Iban)) throw new InvalidOperationException($"{Name}: IBAN niepoprawny");
        }
    }
}
