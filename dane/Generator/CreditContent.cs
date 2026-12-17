using AzureClub.Shared;

namespace AzureClub.Generator;

/// <summary>Dokument wniosku: strony tekstu (źródło dla <c>read_doc</c> w .md i dla warstwy tekstowej PDF).</summary>
internal sealed record CreditDocument(string Id, string FileName, string Name, IReadOnlyList<string> Pages)
{
    public string MdFileName => Path.ChangeExtension(FileName, ".md");
}

/// <summary>Syntetyczne identyfikatory wnioskodawcy (jedno losowanie, wspólne dla dokumentów i wniosku).</summary>
internal sealed record CreditIdentity(string Pesel, string CompanyNip, string EmployerNip, string Iban, string Phone)
{
    public static CreditIdentity Draw(Random random) => new(
        SyntheticData.Pesel(random), SyntheticData.Nip(random), SyntheticData.Nip(random), SyntheticData.Iban(random), SyntheticData.Phone(random));
}

/// <summary>
/// Treść dokumentów wniosku W-2026-0412 (D1–D5). Kwoty, daty i cytaty z tabeli 3.3 są stałe; losowe (deterministycznie) są wyłącznie
/// syntetyczne identyfikatory (PESEL, NIP, IBAN). Strony krótkie: wynik <c>read_doc</c> mieści się w limicie 2 000 B.
/// </summary>
internal static class CreditContent
{
    public const string ApplicationId = "W-2026-0412";

    public static IReadOnlyList<CreditDocument> Documents(CreditIdentity identity)
    {
        var (pesel, companyNip, employerNip, iban, _) = identity;

        return
        [
            new("D1", "zaswiadczenie-o-zarobkach.pdf", "Zaświadczenie o zarobkach",
            [
                $"""
                # Zaświadczenie o zarobkach
                Wingtip IT sp. z o.o., ul. Przykładowa 10, 00-001 Warszawa
                NIP pracodawcy: {employerNip}
                Data wystawienia: 2.09.2026

                Zaświadcza się, że Jan Przykładowy (PESEL {pesel}) jest zatrudniony
                w Wingtip IT sp. z o.o. na stanowisku starszego specjalisty ds. systemów informatycznych.

                Rodzaj umowy: umowa o pracę na czas nieokreślony od 1.03.2019.
                Pracownik nie jest w okresie wypowiedzenia ani w okresie próbnym.
                """,
                """
                # Wynagrodzenie netto (ostatnie 3 miesiące)
                czerwiec 2026: 8 240,15 zł
                lipiec 2026: 8 240,15 zł
                sierpień 2026: 8 240,15 zł

                Średnie wynagrodzenie netto z ostatnich 3 miesięcy: 8 240,15 zł

                Zaświadczenie wydano do celów kredytowych (Contoso Bank S.A.).
                Główna księgowa: Anna Testowa
                """,
            ]),
            new("D2", "wyciag-bank-a-2026-09-11.pdf", "Wyciąg z rachunku osobistego w Banku A (stan na 2026-09-11)",
            [
                StatementMonth(iban, "czerwiec 2026", "2026-06", shop: "312,40", header: true),
                StatementMonth(iban, "lipiec 2026", "2026-07", shop: "187,95", header: false),
                StatementMonth(iban, "sierpień 2026", "2026-08", shop: "264,10", header: false),
                $"""
                # Operacje — wrzesień 2026 (do 11.09)
                2026-09-04 | Northwind Leasing — rata leasingowa | obciążenie 1 180,00 zł
                2026-09-08 | Fabrikam sp. z o.o. — zapłata za fakturę | wpływ 6 000,00 zł
                2026-09-09 | Zakupy kartą debetową — Contoso Sklep sp. z o.o. | obciążenie 129,99 zł
                2026-09-10 | Wingtip IT sp. z o.o. — wynagrodzenie | wpływ 8 240,15 zł

                Saldo na dzień 11.09.2026: 23 874,16 zł
                Koniec wyciągu.
                """,
            ]),
            new("D3", "ceidg-wpis.pdf", "Wpis do CEIDG",
            [
                $"""
                # Wydruk z Centralnej Ewidencji i Informacji o Działalności Gospodarczej
                Przedsiębiorca: Jan Przykładowy
                Firma: Jan Przykładowy — usługi informatyczne (jednoosobowa działalność gospodarcza)
                NIP: {companyNip}
                Status wpisu: aktywny
                Główny kod PKD: 62.02.Z — działalność związana z doradztwem w zakresie informatyki

                Data rozpoczęcia działalności: 2.03.2026
                Adres wykonywania działalności: ul. Przykładowa 5/12, 00-002 Warszawa
                Wydruk z dnia: 8.09.2026
                """,
            ]),
            new("D4", "umowa-karty-bank-a.pdf", "Umowa o kartę kredytową w Banku A",
            [
                """
                # Umowa o kartę kredytową nr KK/2024/000123
                Strony: Bank A S.A. oraz Jan Przykładowy (posiadacz karty).
                Data zawarcia umowy: 14.05.2024

                § 1. Bank udostępnia posiadaczowi kartę kredytową w ramach przyznanego limitu.
                § 2. Limit karty kredytowej: 8 000,00 zł.
                """,
                """
                # Warunki korzystania z karty
                § 3. Karta jest ważna 36 miesięcy od daty wydania i odnawia się automatycznie.
                § 4. Spłata zadłużenia następuje zgodnie z harmonogramem comiesięcznych zestawień.
                § 5. Zmiana limitu wymaga aneksu do umowy.
                Podpisy stron: Bank A S.A., Jan Przykładowy
                """,
            ]),
            new("D5", "operat-szacunkowy.pdf", "Operat szacunkowy lokalu mieszkalnego",
            [
                """
                # Operat szacunkowy — przedmiot wyceny
                Rzeczoznawca majątkowy: Piotr Próbny (dane fikcyjne)
                Przedmiot wyceny: lokal mieszkalny nr 12 przy ul. Przykładowej 5 w Warszawie
                Powierzchnia użytkowa: 52,4 m²
                Cel wyceny: zabezpieczenie kredytu hipotecznego w Contoso Bank S.A.
                Data sporządzenia operatu: 25.08.2026
                """,
                """
                # Operat szacunkowy — metoda wyceny
                Zastosowano podejście porównawcze (metoda korygowania ceny średniej).
                Przyjęto trzy transakcje lokali o zbliżonym standardzie i lokalizacji.
                Średnia cena jednostkowa po korektach: 10 687 zł/m²
                Stan prawny: własność, księga wieczysta bez obciążeń hipotecznych.
                """,
                """
                # Operat szacunkowy — wynik wyceny
                Wartość rynkowa lokalu: 560 000 zł (słownie: pięćset sześćdziesiąt tysięcy złotych)
                Operat jest ważny 12 miesięcy od daty sporządzenia.
                Rzeczoznawca majątkowy: Piotr Próbny
                """,
            ]),
        ];
    }

    private static string StatementMonth(string iban, string month, string datePrefix, string shop, bool header)
    {
        var rows = $"""
            {datePrefix}-04 | Northwind Leasing — rata leasingowa | obciążenie 1 180,00 zł
            {datePrefix}-08 | Fabrikam sp. z o.o. — zapłata za fakturę | wpływ 6 000,00 zł
            {datePrefix}-10 | Wingtip IT sp. z o.o. — wynagrodzenie | wpływ 8 240,15 zł
            {datePrefix}-21 | Zakupy kartą debetową — Contoso Sklep sp. z o.o. | obciążenie {shop} zł
            """;
        return header
            ? $"""
              # Wyciąg z rachunku osobistego — Bank A S.A.
              Właściciel rachunku: Jan Przykładowy
              Rachunek: {iban}
              Data wyciągu: 2026-09-11 (okres od 1.06.2026)

              Operacje — {month}:
              {rows}
              """
            : $"""
              # Operacje — {month}
              {rows}
              """;
    }
}
