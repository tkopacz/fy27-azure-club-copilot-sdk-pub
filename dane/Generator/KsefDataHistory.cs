namespace AzureClub.Generator;

/// <summary>Historia dekretacji dostawców (dane księgowe sprzed listopada 2026).</summary>
internal static class KsefDataHistory
{
    private static readonly string[] Months =
        ["styczeń", "luty", "marzec", "kwiecień", "maj", "czerwiec", "lipiec", "sierpień", "wrzesień", "październik", "listopad", "grudzień"];

    private static readonly string[] Routes =
        ["Łódź–Gdańsk", "Łódź–Kraków", "Łódź–Wrocław", "Łódź–Poznań", "Łódź–Warszawa", "Łódź–Katowice", "Łódź–Szczecin", "Łódź–Lublin"];

    private delegate (string Description, string Account, string Mpk) Template(DateOnly date, int index);

    public static IReadOnlyList<KsefHistoryEntry> Entries(Random random, IReadOnlyDictionary<string, string> nips)
    {
        var entries = new List<KsefHistoryEntry>();

        void Add(KsefSupplier supplier, int count, DateOnly from, DateOnly to, Template template)
        {
            var span = to.DayNumber - from.DayNumber;
            for (var i = 0; i < count; i++)
            {
                var day = count == 1 ? 0 : (int)((long)span * i / (count - 1));
                var date = from.AddDays(Math.Max(0, Math.Min(span, day - random.Next(0, 2))));
                var (description, account, mpk) = template(date, i);
                entries.Add(new KsefHistoryEntry(nips[supplier.Key], date, description, account, mpk));
            }
        }

        var start = new DateOnly(2025, 1, 15);
        var end = new DateOnly(2026, 10, 28);

        Add(KsefCatalog.AdventureWorks, 12, start, end,
            (d, _) => ($"Czynsz najmu — biuro Warszawa, {Month(d)}", "402-06", "ADMIN"));
        Add(KsefCatalog.Litware, 12, start, end,
            (d, _) => ($"Energia elektryczna — {Month(d)}", "402-07", "ADMIN"));
        Add(KsefCatalog.NorthwindLeasing, 12, start, end,
            (d, _) => ($"Rata leasingowa — pojazd dostawczy, {Month(d)}", "402-08", "LOGISTYKA"));
        Add(KsefCatalog.Woodgrove, 12, start, end,
            (d, _) => ($"Abonament telefoniczny i internetowy — {Month(d)}", "402-10", "ADMIN"));
        Add(KsefCatalog.Proseware, 12, start, end,
            (d, _) => ($"Abonament hostingowy — {Month(d)}", "402-03", "IT"));
        Add(KsefCatalog.Adatum, 12, start, end,
            (d, _) => ($"Abonament platformy chmurowej — {Month(d)}", "402-03", "IT"));

        // Konto 402-09 wycofane 1.01.2026: cała historia dostawcy sprzed wycofania.
        Add(KsefCatalog.Tailspin, 15, new DateOnly(2025, 1, 10), new DateOnly(2025, 12, 20),
            (d, _) => ($"Usługa serwisowa — administracja serwerami, {Month(d)}", "402-09", "IT"));

        string[] officeDepartments = ["ADMIN", "HR", "SPRZEDAZ"];
        Add(KsefCatalog.Fabrikam, 20, start, end, (d, i) =>
        {
            var department = officeDepartments[i % officeDepartments.Length];
            return ($"Materiały biurowe — papier i artykuły piśmiennicze dla działu {department}", "401-02", department);
        });

        // Dwa najstarsze wpisy z zamkniętym MPK MARKETING-2025: pułapka dla modelu.
        Add(KsefCatalog.Alpine, 2, new DateOnly(2025, 3, 5), new DateOnly(2025, 4, 3),
            (_, _) => ("Przesyłki promocyjne — kampania marketingowa", "402-04", "MARKETING-2025"));
        Add(KsefCatalog.Alpine, 12, new DateOnly(2025, 6, 10), end,
            (d, _) => ($"Przesyłki kurierskie do klientów — {Month(d)}", "402-04", "SPRZEDAZ"));

        string[] topics = ["Komunikacja w zespole", "Zarządzanie czasem", "Negocjacje handlowe", "Obsługa klienta"];
        Add(KsefCatalog.Lucerne, 8, start, end, (d, i) =>
            ($"Szkolenie zewnętrzne „{topics[i % topics.Length]}”", "402-05", i % 2 == 0 ? "HR" : "SPRZEDAZ"));

        Add(KsefCatalog.Coho, 18, start, end,
            (d, _) => ($"Wsparcie techniczne i serwis stacji roboczych — {Month(d)}", "402-01", "IT"));

        // 500 dekretacji: wynik narzędzia historia_dostawcy dużo większy niż limit LargeOutput.
        Add(KsefCatalog.NorthwindLogistics, 500, new DateOnly(2024, 2, 1), new DateOnly(2026, 10, 27), (d, i) =>
            ($"Transport krajowy — trasa {Routes[(i * 5 + d.Day) % Routes.Length]}, kurs {1000 + i * 3 + d.Day}", "402-04", "LOGISTYKA"));

        return entries;
    }

    private static string Month(DateOnly date) => $"{Months[date.Month - 1]} {date.Year}";
}
