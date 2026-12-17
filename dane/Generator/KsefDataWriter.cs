using System.Globalization;
using System.Text;
using System.Xml;

namespace AzureClub.Generator;

/// <summary>Zapis faktur w kształcie FA(3) (podzbiór pól) oraz plików CSV zestawu „ksef”.</summary>
internal static class KsefDataWriter
{
    private const string XmlNamespace = "http://crd.gov.pl/wzor/2025/06/25/13775/";

    public static string Xml(KsefInvoice invoice, string sellerNip, string buyerNip, DateOnly issueDate, string createdAt)
    {
        var text = new StringBuilder();
        text.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n");

        var settings = new XmlWriterSettings
        {
            OmitXmlDeclaration = true,
            Indent = true,
            IndentChars = "  ",
            NewLineChars = "\n",
            NewLineHandling = NewLineHandling.Replace,
        };

        using (var xml = XmlWriter.Create(text, settings))
        {
            xml.WriteStartElement("Faktura", XmlNamespace);

            xml.WriteStartElement("Naglowek", XmlNamespace);
            xml.WriteStartElement("KodFormularza", XmlNamespace);
            xml.WriteAttributeString("kodSystemowy", "FA (3)");
            xml.WriteAttributeString("wersjaSchemy", "1-0E");
            xml.WriteString("FA");
            xml.WriteEndElement();
            xml.WriteElementString("WariantFormularza", XmlNamespace, "3");
            xml.WriteElementString("DataWytworzeniaFa", XmlNamespace, createdAt);
            xml.WriteEndElement();

            Party(xml, "Podmiot1", sellerNip, invoice.Supplier.Name, jstGv: false);
            Party(xml, "Podmiot2", buyerNip, KsefCatalog.BuyerName, jstGv: true);

            xml.WriteStartElement("Fa", XmlNamespace);
            var date = issueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            Element(xml, "KodWaluty", invoice.Currency);
            Element(xml, "P_1", date);
            Element(xml, "P_2", invoice.Number);
            Element(xml, "P_6", date);
            Element(xml, "P_13_1", KsefCatalog.Amount(invoice.NetTotal));
            Element(xml, "P_14_1", KsefCatalog.Amount(invoice.Vat));
            Element(xml, "P_15", KsefCatalog.Amount(invoice.Gross));

            for (var i = 0; i < invoice.Items.Count; i++)
            {
                var item = invoice.Items[i];
                xml.WriteStartElement("FaWiersz", XmlNamespace);
                Element(xml, "NrWierszaFa", (i + 1).ToString(CultureInfo.InvariantCulture));
                Element(xml, "P_7", item.Name);
                Element(xml, "P_8A", item.Unit);
                Element(xml, "P_8B", item.Quantity.ToString("0.##", CultureInfo.InvariantCulture));
                Element(xml, "P_9A", KsefCatalog.Amount(item.Price));
                Element(xml, "P_11", KsefCatalog.Amount(item.NetValue));
                Element(xml, "P_12", "23");
                xml.WriteEndElement();
            }
            xml.WriteEndElement();

            xml.WriteEndElement();
        }

        text.Append('\n');
        return text.ToString();
    }

    private static void Party(XmlWriter xml, string name, string nip, string partyName, bool jstGv)
    {
        xml.WriteStartElement(name, XmlNamespace);
        xml.WriteStartElement("DaneIdentyfikacyjne", XmlNamespace);
        Element(xml, "NIP", nip);
        Element(xml, "Nazwa", partyName);
        xml.WriteEndElement();
        if (jstGv)
        {
            Element(xml, "JST", "2");
            Element(xml, "GV", "2");
        }
        xml.WriteEndElement();
    }

    private static void Element(XmlWriter xml, string name, string value) =>
        xml.WriteElementString(name, XmlNamespace, value);

    public static string Csv(IEnumerable<string> header, IEnumerable<IEnumerable<string>> rows)
    {
        var text = new StringBuilder();
        text.Append(string.Join(',', header)).Append('\n');
        foreach (var row in rows) text.Append(string.Join(',', row.Select(Field))).Append('\n');
        return text.ToString();
    }

    private static string Field(string value) =>
        value.AsSpan().IndexOfAny(",\"\n\r") >= 0 ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : value;

    public static string YesNo(bool value) => value ? "tak" : "nie";
}
