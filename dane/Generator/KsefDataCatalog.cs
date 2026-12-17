using System.Globalization;

namespace AzureClub.Generator;

internal sealed record KsefAccount(string Number, string Name, bool Active, bool MpkRequired, string Successor, string InactiveSince);

internal sealed record KsefMpk(string Code, string Name, bool Active);

internal sealed record KsefRule(string Account, string Mpk, string Category, string[] Keywords);

internal sealed record KsefSupplier(string Key, string Name, bool Known, KsefRule? Rule);

internal sealed record KsefLineItem(string Name, string Unit, decimal Quantity, decimal Price)
{
    public decimal NetValue => Math.Round(Quantity * Price, 2, MidpointRounding.AwayFromZero);
}

/// <param name="HeaderNetTotal">Suma P_13_1 zapisana na fakturze; null = suma pozycji (poprawna faktura).</param>
internal sealed record KsefInvoice(string Number, KsefSupplier Supplier, string Currency, IReadOnlyList<KsefLineItem> Items, decimal? HeaderNetTotal = null)
{
    public decimal ItemsTotal => Items.Sum(p => p.NetValue);

    public decimal NetTotal => HeaderNetTotal ?? ItemsTotal;

    public decimal Vat => Math.Round(NetTotal * 0.23m, 2, MidpointRounding.AwayFromZero);

    public decimal Gross => NetTotal + Vat;
}

internal sealed record KsefHistoryEntry(string Nip, DateOnly Date, string Description, string Account, string Mpk);

/// <summary>Stałe słowniki zestawu „ksef”: plan kont, MPK, dostawcy z regułami (sekcja 4.3 specyfikacji).</summary>
internal static class KsefCatalog
{
    public const string BuyerName = "Contoso Sklep sp. z o.o.";

    public static readonly IReadOnlyList<KsefAccount> ChartOfAccounts =
    [
        new("010-04", "Środki trwałe — zespoły komputerowe", true, false, "", ""),
        new("401-02", "Materiały biurowe", true, true, "", ""),
        new("401-03", "Wyposażenie niskocenne", true, true, "", ""),
        new("402-01", "Usługi IT", true, true, "", ""),
        new("402-03", "Licencje i subskrypcje", true, true, "", ""),
        new("402-04", "Usługi transportowe", true, true, "", ""),
        new("402-05", "Szkolenia zewnętrzne", true, true, "", ""),
        new("402-06", "Czynsze i opłaty eksploatacyjne najmu", true, true, "", ""),
        new("402-07", "Energia elektryczna i media", true, true, "", ""),
        new("402-08", "Leasing operacyjny", true, true, "", ""),
        new("402-09", "Usługi pozostałe", false, true, "402-01", "2026-01-01"),
        new("402-10", "Łączność i internet", true, true, "", ""),
        new("409-02", "Pozostałe koszty rodzajowe", true, true, "", ""),
    ];

    public static readonly IReadOnlyList<KsefMpk> Mpk =
    [
        new("IT", "Dział IT", true),
        new("HR", "Dział HR i kadry", true),
        new("SPRZEDAZ", "Dział sprzedaży", true),
        new("LOGISTYKA", "Logistyka i magazyn", true),
        new("ADMIN", "Administracja", true),
        new("MARKETING-2025", "Marketing 2025 (zamknięte)", false),
    ];

    public static readonly KsefSupplier AdventureWorks = new("adventureworks", "Adventure Works Nieruchomości sp. z o.o.", true,
        new("402-06", "ADMIN", "czynsz", ["czynsz", "opłata eksploatacyjna"]));

    public static readonly KsefSupplier Litware = new("litware", "Litware Energia S.A.", true,
        new("402-07", "ADMIN", "energia", ["energia elektryczna", "opłata dystrybucyjna"]));

    public static readonly KsefSupplier NorthwindLeasing = new("northwind-leasing", "Northwind Leasing sp. z o.o.", true,
        new("402-08", "LOGISTYKA", "leasing", ["rata leasingowa"]));

    public static readonly KsefSupplier Woodgrove = new("woodgrove", "Woodgrove Telekom sp. z o.o.", true,
        new("402-10", "ADMIN", "abonament", ["abonament telefoniczny", "abonament internetowy"]));

    public static readonly KsefSupplier Proseware = new("proseware", "Proseware Hosting sp. z o.o.", true,
        new("402-03", "IT", "abonament", ["abonament hostingowy"]));

    public static readonly KsefSupplier Adatum = new("adatum", "Adatum Cloud Services sp. z o.o.", true,
        new("402-03", "IT", "abonament", ["abonament platformy chmurowej"]));

    public static readonly KsefSupplier Tailspin = new("tailspin", "Tailspin Serwis sp. z o.o.", true, null);

    public static readonly KsefSupplier NorthwindLogistics = new("northwind-logistyka", "Northwind Logistyka sp. z o.o.", true, null);

    public static readonly KsefSupplier Fabrikam = new("fabrikam", "Fabrikam sp. z o.o.", true, null);

    public static readonly KsefSupplier Alpine = new("alpine", "Alpine Kurier sp. z o.o.", true, null);

    public static readonly KsefSupplier Lucerne = new("lucerne", "Lucerne Academy sp. z o.o.", true, null);

    public static readonly KsefSupplier Coho = new("coho", "Coho IT Support sp. z o.o.", true, null);

    public static readonly KsefSupplier Wingtip = new("wingtip", "Wingtip IT sp. z o.o.", false, null);

    public static readonly KsefSupplier BlueYonder = new("blueyonder", "Blue Yonder Consulting sp. z o.o.", false, null);

    public static readonly IReadOnlyList<KsefSupplier> Suppliers =
    [
        AdventureWorks, Litware, NorthwindLeasing, Woodgrove, Proseware, Adatum,
        Tailspin, NorthwindLogistics, Fabrikam, Alpine, Lucerne, Coho, Wingtip, BlueYonder,
    ];

    /// <summary>NIP-y z prefiksem 000 i poprawną sumą kontrolną, w stałej kolejności (nabywca, potem dostawcy).</summary>
    public static (string Buyer, IReadOnlyDictionary<string, string> Suppliers) Nips(Random random)
    {
        var used = new HashSet<string>();
        string Next()
        {
            while (true)
            {
                var nip = AzureClub.Shared.SyntheticData.Nip(random);
                if (used.Add(nip)) return nip;
            }
        }

        var buyer = Next();
        var suppliers = Suppliers.ToDictionary(d => d.Key, _ => Next());
        return (buyer, suppliers);
    }

    public static string Amount(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture);
}
