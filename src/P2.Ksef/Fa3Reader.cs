using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace P2.Ksef;

public sealed class Fa3Exception(string message, Exception? innerException = null) : Exception(message, innerException);

/// <summary>Czytnik faktur FA(3) (podzbiór pól); dopasowanie elementów po nazwie lokalnej, bez walidacji XSD.</summary>
public static class Fa3Reader
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static Invoice Load(string path)
    {
        try
        {
            return Parse(File.ReadAllText(path, Encoding.UTF8));
        }
        catch (Fa3Exception e)
        {
            throw new Fa3Exception($"{Path.GetFileName(path)}: {e.Message}", e);
        }
    }

    public static Invoice Parse(string xml)
    {
        XDocument document;
        try
        {
            document = XDocument.Parse(xml);
        }
        catch (System.Xml.XmlException e)
        {
            throw new Fa3Exception("niepoprawny XML: " + e.Message, e);
        }

        var root = document.Root ?? throw new Fa3Exception("pusty dokument");
        var header = Required(root, "Naglowek");
        var seller = PartyFrom(Required(root, "Podmiot1"));
        var buyer = PartyFrom(Required(root, "Podmiot2"));
        var fa = Required(root, "Fa");

        var lines = fa.Elements().Where(e => e.Name.LocalName == "FaWiersz").Select(Line).OrderBy(w => w.Number).ToList();
        if (lines.Count == 0) throw new Fa3Exception("brak elementów FaWiersz");

        return new Invoice(
            Number: Text(fa, "P_2"),
            IssueDate: DateOnly.ParseExact(Text(fa, "P_1"), "yyyy-MM-dd", Inv),
            CreatedAt: DateTimeOffset.Parse(Text(header, "DataWytworzeniaFa"), Inv, DateTimeStyles.AssumeUniversal),
            Seller: seller,
            Buyer: buyer,
            Currency: Text(fa, "KodWaluty"),
            NetTotal: Number(fa, "P_13_1"),
            Vat: Number(fa, "P_14_1"),
            Gross: Number(fa, "P_15"),
            Lines: lines);
    }

    private static Party PartyFrom(XElement element)
    {
        var data = Required(element, "DaneIdentyfikacyjne");
        return new Party(Text(data, "NIP"), Text(data, "Nazwa"));
    }

    private static InvoiceLine Line(XElement element) => new(
        Number: (int)Number(element, "NrWierszaFa"),
        Name: Text(element, "P_7"),
        Unit: Text(element, "P_8A"),
        Quantity: Number(element, "P_8B"),
        UnitNetPrice: Number(element, "P_9A"),
        NetValue: Number(element, "P_11"),
        VatRate: Number(element, "P_12"));

    private static XElement Required(XElement parent, string name) =>
        parent.Elements().FirstOrDefault(e => e.Name.LocalName == name)
        ?? throw new Fa3Exception($"brak elementu {name}");

    private static string Text(XElement parent, string name) =>
        Required(parent, name).Value.Trim() is { Length: > 0 } value ? value : throw new Fa3Exception($"pusty element {name}");

    private static decimal Number(XElement parent, string name)
    {
        var text = Text(parent, name);
        return decimal.TryParse(text, NumberStyles.Number, Inv, out var value)
            ? value
            : throw new Fa3Exception($"element {name} nie jest liczbą: „{text}”");
    }

    /// <summary>Zwięzły tekst faktury dla modelu: kwoty w zapisie niezależnym od kultury (kropka, dwa miejsca).</summary>
    public static string ToPrompt(this Invoice invoice)
    {
        var text = new StringBuilder();
        text.Append("Faktura ").Append(invoice.Number).Append(" z ").AppendLine(invoice.IssueDate.ToString("yyyy-MM-dd", Inv));
        text.Append("Sprzedawca: ").Append(invoice.Seller.Name).Append(" (NIP ").Append(invoice.Seller.Nip).AppendLine(")");
        text.Append("Waluta: ").AppendLine(invoice.Currency);
        text.AppendLine("Pozycje:");
        foreach (var w in invoice.Lines)
        {
            text.Append(w.Number.ToString(Inv)).Append(". ").Append(w.Name)
                .Append(" | ").Append(w.Quantity.ToString("0.##", Inv)).Append(' ').Append(w.Unit)
                .Append(" × ").Append(Amount(w.UnitNetPrice))
                .Append(" | netto ").Append(Amount(w.NetValue))
                .Append(" | VAT ").Append(w.VatRate.ToString("0.##", Inv)).AppendLine("%");
        }
        text.Append("Suma netto: ").Append(Amount(invoice.NetTotal)).Append(' ').Append(invoice.Currency);
        return text.ToString();
    }

    private static string Amount(decimal amount) => amount.ToString("0.00", Inv);
}
