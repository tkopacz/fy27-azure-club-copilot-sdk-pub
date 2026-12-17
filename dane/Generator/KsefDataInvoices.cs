namespace AzureClub.Generator;

/// <summary>Czterdzieści faktur zestawu „ksef”: 27 z regułą dostawcy, 1 w EUR i 12 dla agenta (sekcja 4.3 specyfikacji).</summary>
internal static class KsefDataInvoices
{
    private static readonly string[] Locations =
        ["biuro Warszawa", "magazyn Łódź", "salon Kraków", "salon Gdańsk", "salon Wrocław", "biuro Poznań"];

    public static IReadOnlyList<KsefInvoice> Generate(Random random)
    {
        var invoices = new List<KsefInvoice>();

        void Add(int nr, KsefSupplier supplier, params KsefLineItem[] items) =>
            invoices.Add(new KsefInvoice(Number(nr), supplier, "PLN", items));

        static KsefLineItem P(string name, string unit, decimal quantity, decimal price) => new(name, unit, quantity, price);

        decimal Price(int from, int to) => random.Next(from * 100, to * 100 + 1) / 100m;

        // 27 faktur z regułą dostawcy.
        int[] numbersAw = [140, 144, 150, 159, 167, 174];
        for (var i = 0; i < numbersAw.Length; i++)
            Add(numbersAw[i], KsefCatalog.AdventureWorks,
                P($"Czynsz najmu — {Locations[i]}, listopad 2026", "usł.", 1, Price(6000, 14000)),
                P($"Opłata eksploatacyjna — {Locations[i]}, listopad 2026", "usł.", 1, Price(900, 2200)));

        int[] numbersLitware = [141, 145, 153, 161, 170, 176];
        for (var i = 0; i < numbersLitware.Length; i++)
            Add(numbersLitware[i], KsefCatalog.Litware,
                P($"Energia elektryczna — {Locations[i]}, listopad 2026", "usł.", 1, Price(1800, 7500)),
                P($"Opłata dystrybucyjna — {Locations[i]}, listopad 2026", "usł.", 1, Price(350, 1400)));

        int[] numbersLeasing = [142, 146, 154, 162, 172, 177];
        string[] vehicles = ["Renault Master", "Fiat Ducato", "Ford Transit", "Mercedes Sprinter", "Iveco Daily", "Peugeot Boxer"];
        for (var i = 0; i < numbersLeasing.Length; i++)
            Add(numbersLeasing[i], KsefCatalog.NorthwindLeasing,
                P($"Rata leasingowa — {vehicles[i]}, umowa LS/2024/{101 + i * 7:0000}, listopad 2026", "usł.", 1, Price(2400, 4800)));

        int[] numbersTelecom = [148, 156, 164, 173, 178];
        for (var i = 0; i < numbersTelecom.Length; i++)
            Add(numbersTelecom[i], KsefCatalog.Woodgrove,
                P($"Abonament telefoniczny — {10 + i * 5} kart SIM, {Locations[i]}, listopad 2026", "usł.", 1, Price(450, 1300)),
                P($"Abonament internetowy — łącze światłowodowe, {Locations[i]}, listopad 2026", "usł.", 1, Price(250, 700)));

        int[] numbersHosting = [151, 165, 168, 179];
        string[] servers = ["sklep-prod", "sklep-test", "poczta", "kopie-zapasowe"];
        for (var i = 0; i < numbersHosting.Length; i++)
            Add(numbersHosting[i], KsefCatalog.Proseware,
                P($"Abonament hostingowy — serwer {servers[i]}, listopad 2026", "usł.", 1, Price(380, 1900)));

        // 1 faktura w EUR: reguła dostawcy pasuje, ale waluta ≠ PLN ma pierwszeństwo.
        invoices.Add(new KsefInvoice(Number(157), KsefCatalog.Adatum, "EUR",
            [new("Abonament platformy chmurowej — plan Standard, listopad 2026", "usł.", 1, 1450.00m)]));

        // 12 faktur dla agenta.
        Add(147, KsefCatalog.Wingtip,
            P("Laptop 14\" (i7, 32 GB) dla zespołu IT", "szt.", 3, 12400.00m),
            P("Subskrypcja oprogramowania do zarządzania projektami, 12 mies., 25 użytkowników", "usł.", 1, 7500.00m),
            P("Szkolenie „Bezpieczeństwo chmury” dla zespołu IT, 2 dni, 6 osób", "usł.", 1, 9600.00m));

        Add(152, KsefCatalog.Tailspin,
            P("Administracja serwerami i kopie zapasowe, listopad 2026 — dział IT", "usł.", 1, 4200.00m),
            P("Monitoring infrastruktury sieciowej, listopad 2026 — dział IT", "usł.", 1, 1350.00m));

        Add(160, KsefCatalog.NorthwindLogistics,
            P("Transport krajowy, trasa Łódź–Gdańsk, listopad 2026 — logistyka", "usł.", 1, 3150.00m));

        // Suma w nagłówku (P_13_1) różni się o 30,00 zł od sumy pozycji: błąd danych, nie modelu.
        var items0163 = new KsefLineItem[]
        {
            P("Papier ksero A4 80 g/m² dla działu administracji", "op.", 30, 17.90m),
            P("Koperty bąbelkowe dla działu sprzedaży", "op.", 20, 41.50m),
        };
        invoices.Add(new KsefInvoice(Number(163), KsefCatalog.Fabrikam, "PLN", items0163, items0163.Sum(p => p.NetValue) + 30.00m));

        Add(171, KsefCatalog.BlueYonder,
            P("Usługa wg umowy 12/2026", "usł.", 1, 6800.00m));

        // 7 typowych faktur: materiały biurowe, transport, szkolenie, usługi IT.
        Add(143, KsefCatalog.Fabrikam,
            P("Papier ksero A4 80 g/m² (ryza 500 ark.) dla działu administracji", "op.", 20, 17.90m),
            P("Segregatory A4 dla działu HR", "szt.", 40, 6.80m),
            P("Długopisy żelowe dla zespołu sprzedaży", "op.", 12, 24.50m));
        Add(169, KsefCatalog.Fabrikam,
            P("Toner czarny do drukarki laserowej dla działu administracji", "szt.", 3, 389.00m),
            P("Zszywki, spinacze i taśma klejąca dla działu HR", "kpl.", 10, 18.40m));
        Add(149, KsefCatalog.Alpine,
            P("Przesyłki kurierskie krajowe do klientów sklepu internetowego, listopad 2026 — dział sprzedaży", "usł.", 1, 2340.00m));
        Add(158, KsefCatalog.Alpine,
            P("Transport palet z magazynu centralnego do salonów, trasa Łódź–Kraków — logistyka", "usł.", 4, 610.00m),
            P("Transport palet z magazynu centralnego do salonów, trasa Łódź–Gdańsk — logistyka", "usł.", 2, 740.00m));
        Add(166, KsefCatalog.Lucerne,
            P("Szkolenie „Skuteczna sprzedaż konsultacyjna”, 1 dzień, 8 osób — dział sprzedaży", "usł.", 1, 5200.00m));
        Add(155, KsefCatalog.Coho,
            P("Serwis i konserwacja stacji roboczych, listopad 2026 — dział IT", "usł.", 1, 3800.00m),
            P("Wsparcie techniczne użytkowników (helpdesk), 24 godz. — dział IT", "usł.", 24, 140.00m));
        Add(175, KsefCatalog.Coho,
            P("Konfiguracja i wdrożenie stanowisk pracy dla nowych pracowników, 6 stanowisk — dział IT", "usł.", 6, 420.00m),
            P("Migracja poczty elektronicznej do nowej usługi — dział IT", "usł.", 1, 2900.00m));

        return [.. invoices.OrderBy(f => f.Number, StringComparer.Ordinal)];
    }

    private static string Number(int nr) => $"FA/2026/11/{nr:0000}";
}
