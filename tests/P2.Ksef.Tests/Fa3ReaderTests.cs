namespace P2.Ksef.Tests;

public class Fa3ReaderTests
{
    private const string Xml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <Faktura xmlns="http://crd.gov.pl/wzor/2025/06/25/13775/">
          <Naglowek>
            <KodFormularza kodSystemowy="FA (3)" wersjaSchemy="1-0E">FA</KodFormularza>
            <WariantFormularza>3</WariantFormularza>
            <DataWytworzeniaFa>2026-11-12T08:15:00Z</DataWytworzeniaFa>
          </Naglowek>
          <Podmiot1>
            <DaneIdentyfikacyjne><NIP>0001234562</NIP><Nazwa>Wingtip IT sp. z o.o.</Nazwa></DaneIdentyfikacyjne>
          </Podmiot1>
          <Podmiot2>
            <DaneIdentyfikacyjne><NIP>0004213371</NIP><Nazwa>Contoso Sklep sp. z o.o.</Nazwa></DaneIdentyfikacyjne>
            <JST>2</JST>
            <GV>2</GV>
          </Podmiot2>
          <Fa>
            <KodWaluty>PLN</KodWaluty>
            <P_1>2026-11-12</P_1>
            <P_2>FA/2026/11/0147</P_2>
            <P_6>2026-11-12</P_6>
            <P_13_1>54300.00</P_13_1>
            <P_14_1>12489.00</P_14_1>
            <P_15>66789.00</P_15>
            <FaWiersz>
              <NrWierszaFa>1</NrWierszaFa>
              <P_7>Laptop 14" (i7, 32 GB) dla zespołu IT</P_7>
              <P_8A>szt.</P_8A>
              <P_8B>3</P_8B>
              <P_9A>12400.00</P_9A>
              <P_11>37200.00</P_11>
              <P_12>23</P_12>
            </FaWiersz>
            <FaWiersz>
              <NrWierszaFa>2</NrWierszaFa>
              <P_7>Subskrypcja, 12 mies.</P_7>
              <P_8A>usł.</P_8A>
              <P_8B>1</P_8B>
              <P_9A>17100.00</P_9A>
              <P_11>17100.00</P_11>
              <P_12>23</P_12>
            </FaWiersz>
          </Fa>
        </Faktura>
        """;

    [Fact]
    public void Parses_header_parties_and_totals()
    {
        var invoice = Fa3Reader.Parse(Xml);

        invoice.Number.ShouldBe("FA/2026/11/0147");
        invoice.IssueDate.ShouldBe(new DateOnly(2026, 11, 12));
        invoice.CreatedAt.ShouldBe(new DateTimeOffset(2026, 11, 12, 8, 15, 0, TimeSpan.Zero));
        invoice.Seller.ShouldBe(new Party("0001234562", "Wingtip IT sp. z o.o."));
        invoice.Buyer.Name.ShouldBe("Contoso Sklep sp. z o.o.");
        invoice.Currency.ShouldBe("PLN");
        invoice.NetTotal.ShouldBe(54300.00m);
        invoice.Vat.ShouldBe(12489.00m);
        invoice.Gross.ShouldBe(66789.00m);
    }

    [Fact]
    public void Parses_lines_with_quantities_and_prices()
    {
        var invoice = Fa3Reader.Parse(Xml);

        invoice.Lines.Count.ShouldBe(2);
        invoice.Lines[0].ShouldBe(new InvoiceLine(1, "Laptop 14\" (i7, 32 GB) dla zespołu IT", "szt.", 3m, 12400.00m, 37200.00m, 23m));
        invoice.Lines[1].Unit.ShouldBe("usł.");
        invoice.Lines[1].NetValue.ShouldBe(17100.00m);
    }

    [Fact]
    public void Prompt_contains_number_seller_lines_and_net_total()
    {
        var prompt = Fa3Reader.Parse(Xml).ToPrompt();

        prompt.ShouldContain("FA/2026/11/0147");
        prompt.ShouldContain("Wingtip IT sp. z o.o. (NIP 0001234562)");
        prompt.ShouldContain("Waluta: PLN");
        prompt.ShouldContain("1. Laptop 14\" (i7, 32 GB) dla zespołu IT | 3 szt. × 12400.00 | netto 37200.00 | VAT 23%");
        prompt.ShouldContain("Suma netto: 54300.00");
    }

    [Fact]
    public void Missing_required_field_reports_readable_error()
    {
        var withoutNumber = Xml.Replace("<P_2>FA/2026/11/0147</P_2>", "");

        Should.Throw<Fa3Exception>(() => Fa3Reader.Parse(withoutNumber)).Message.ShouldContain("P_2");
    }
}
