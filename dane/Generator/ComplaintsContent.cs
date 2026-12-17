namespace AzureClub.Generator;

/// <summary>Jedna reklamacja przychodząca e-mailem; kategoria i priorytet to wzorcowa odpowiedź, nie trafia do treści.</summary>
internal sealed record Complaint(
    int Number,
    string Customer,
    string Category,
    string Priority,
    string Date,
    string Subject,
    string Body);

/// <summary>
/// Treści reklamacji R-0001…R-0020. Znaczniki {pesel}, {iban}, {ibanzwarty}, {nip}, {nipmyslniki}, {tel}
/// są podmieniane fikcyjnymi, formalnie poprawnymi wartościami klienta (sekcja 2.6).
/// </summary>
internal static class ComplaintsContent
{
    public static readonly Complaint[] All =
    [
        new(1, "jan", "karta", "wysoki", "2026-11-05 08:12", "Nieautoryzowane transakcje kartą debetową",
            """
            Dzień dobry,

            w nocy z 3 na 4 listopada na mojej karcie debetowej pojawiły się trzy transakcje, których nie wykonywałem: 489,00 zł, 399,00 zł i 361,00 zł (łącznie 1 249,00 zł) w sklepach internetowych za granicą. Kartę cały czas miałem przy sobie.

            Proszę o pilną blokadę karty, zwrot środków i wydanie nowej karty. Jestem dostępny pod numerem {tel}.

            Z poważaniem
            Jan Przykładowy
            """),
        new(2, "anna", "przelew", "normalny", "2026-11-14 10:03", "Przelew nie dotarł do odbiorcy",
            """
            Dzień dobry,

            12 listopada zleciłam przelew na kwotę 3 800,00 zł z rachunku {iban}. W bankowości internetowej przelew ma status „zrealizowany”, ale odbiorca twierdzi, że środków nie otrzymał. Proszę o sprawdzenie, gdzie są pieniądze.

            Pozdrawiam
            Anna Testowa
            """),
        new(3, "piotr", "kredyt", "normalny", "2026-11-16 17:40", "Zła wysokość raty kredytu gotówkowego",
            """
            Szanowni Państwo,

            zgodnie z umową rata mojego kredytu gotówkowego wynosi 1 126,30 zł, a z rachunku pobrano 1 184,50 zł. Różnica to 58,20 zł i nic nie zmieniałem w umowie. Mój PESEL: {pesel}.

            Proszę o wyjaśnienie i korektę.

            Piotr Próbny
            """),
        new(4, "fabrikam", "konto", "wysoki", "2026-11-18 07:55", "Zablokowany rachunek firmowy",
            """
            Dzień dobry,

            od 17 listopada rachunek firmowy spółki Fabrikam sp. z o.o. (NIP {nip}) jest zablokowany i nie możemy wysłać przelewów z wynagrodzeniami. Numer rachunku: {iban}.

            Proszę o pilne odblokowanie rachunku. Kontakt telefoniczny: {tel}.

            Anna Testowa
            Fabrikam sp. z o.o.
            """),
        new(5, "jan", "inne", "normalny", "2026-11-19 12:21", "Brak potwierdzenia zmiany danych kontaktowych",
            """
            Dzień dobry,

            dwa tygodnie temu zmieniłem w bankowości internetowej numer telefonu na {tel} i do dziś nie dostałem potwierdzenia ani listu z bankiem. Nie wiem, czy zmiana została zapisana. PESEL do weryfikacji: {pesel}.

            Jan Przykładowy
            """),
        new(6, "anna", "karta", "normalny", "2026-11-20 09:30", "Nie dostarczono karty kredytowej",
            """
            Dzień dobry,

            karta kredytowa miała dotrzeć kurierem do 10 listopada. Kurier nie pojawił się ani razu, a infolinia nie umiała podać nowego terminu. Proszę o ponowną wysyłkę albo odbiór w oddziale. Telefon: {tel}.

            Anna Testowa
            """),
        new(7, "jan", "przelew", "wysoki", "2026-11-23 15:47", "Przelew na błędny rachunek",
            """
            Dzień dobry,

            22 listopada przez pomyłkę wykonałem przelew na kwotę 12 500,00 zł na niewłaściwy numer rachunku (przestawiłem dwie cyfry). Przelew poszedł z mojego rachunku {iban}.

            Proszę o pilne wszczęcie procedury zwrotu środków od odbiorcy. Moje dane: PESEL {pesel}, telefon {tel}.

            Jan Przykładowy
            """),
        new(8, "northwind", "przelew", "wysoki", "2026-11-24 08:05", "Niewykonany przelew zbiorczy",
            """
            Dzień dobry,

            przelew zbiorczy z 23 listopada na 18 pozycji (łącznie 46 320,00 zł) z rachunku spółki {iban}, NIP {nipmyslniki}, nie został wykonany, a środki są nadal zablokowane. Kierowcy czekają na wypłaty.

            Prosimy o kontakt pod numerem {tel}.

            Piotr Próbny
            Northwind Logistyka
            """),
        new(9, "piotr", "konto", "normalny", "2026-11-25 18:10", "Opłata za prowadzenie konta mimo promocji",
            """
            Szanowni Państwo,

            z mojego rachunku pobrano 19,00 zł opłaty za prowadzenie konta, choć w ofercie, z której korzystam, pierwsze 12 miesięcy jest bez opłat. Mój PESEL: {pesel}.

            Proszę o zwrot opłaty.

            Piotr Próbny
            """),
        new(10, "anna", "kredyt", "wysoki", "2026-11-26 11:25", "Wstrzymana wypłata transzy kredytu hipotecznego",
            """
            Dzień dobry,

            druga transza kredytu hipotecznego (85 000,00 zł) miała zostać wypłacona 20 listopada, a deweloper czeka na pieniądze i grozi odstąpieniem od umowy. W banku nikt nie potrafi mi powiedzieć, czego brakuje.

            Proszę o pilną odpowiedź. PESEL: {pesel}, telefon: {tel}.

            Anna Testowa
            """),
        new(11, "jan", "karta", "normalny", "2026-11-27 13:02", "Podwójne obciążenie za jedną transakcję",
            """
            Dzień dobry,

            25 listopada zapłaciłem kartą w sklepie Contoso Sklep sp. z o.o. kwotę 342,90 zł, a z rachunku {ibanzwarty} zniknęła ona dwukrotnie. Proszę o zwrot drugiej płatności.

            Jan Przykładowy
            """),
        new(12, "fabrikam", "konto", "normalny", "2026-11-30 14:48", "Prowizje za przelewy zagraniczne wyższe niż w taryfie",
            """
            Dzień dobry,

            spółka Fabrikam sp. z o.o. (NIP {nipmyslniki}) płaci za każdy przelew SEPA 25,00 zł, choć w taryfie dla firm jest 15,00 zł. Dotyczy to wszystkich przelewów z listopada z rachunku {iban}.

            Prosimy o korektę prowizji.

            Anna Testowa
            """),
        new(13, "piotr", "inne", "normalny", "2026-12-01 09:15", "Bardzo długie oczekiwanie na infolinii",
            """
            Szanowni Państwo,

            w poniedziałek czekałem na połączenie z konsultantem 48 minut, a potem rozmowa została przerwana. Proszę o kontakt w sprawie limitu karty pod numerem {tel}.

            Piotr Próbny
            """),
        new(14, "anna", "przelew", "normalny", "2026-12-02 07:40", "Niewykonane zlecenie stałe na czynsz",
            """
            Dzień dobry,

            zlecenie stałe na czynsz (1 450,00 zł) z rachunku {iban} nie zostało wykonane 1 grudnia, mimo że na koncie były środki. Mam teraz zaległość u wynajmującego. PESEL: {pesel}.

            Proszę o wyjaśnienie i ponowne wykonanie zlecenia.

            Anna Testowa
            """),
        new(15, "jan", "kredyt", "wysoki", "2026-12-03 16:20", "Odsetki karne mimo terminowej spłaty raty",
            """
            Dzień dobry,

            naliczono mi 214,70 zł odsetek karnych za rzekomo spóźnioną ratę kredytu. Ratę zapłaciłem 5 listopada, w terminie, z rachunku {iban}. Mam potwierdzenie przelewu. PESEL: {pesel}.

            Proszę o wycofanie odsetek, bo w przeciwnym razie wystąpię na drogę sądową.

            Jan Przykładowy
            """),
        new(16, "northwind", "karta", "wysoki", "2026-12-04 06:50", "Zablokowane karty firmowe podczas delegacji",
            """
            Dzień dobry,

            cztery karty firmowe spółki Northwind Logistyka (NIP {nip}) zostały zablokowane, a kierowcy są w trasie i nie mogą zapłacić za paliwo ani opłaty drogowe.

            Prosimy o natychmiastowe odblokowanie. Telefon do dyspozytora: {tel}.

            Piotr Próbny
            Northwind Logistyka
            """),
        new(17, "piotr", "konto", "wysoki", "2026-12-07 02:30", "Podejrzane logowanie do bankowości internetowej",
            """
            Szanowni Państwo,

            6 grudnia o 02:14 ktoś zalogował się do mojej bankowości internetowej z nieznanego urządzenia; dostałem SMS-y z kodami, których nie zamawiałem. Nie wiem, czy ktoś zdążył wykonać przelew.

            Proszę o zablokowanie dostępu i kontakt pod numerem {tel}. PESEL: {pesel}.

            Piotr Próbny
            """),
        new(18, "anna", "inne", "normalny", "2026-12-08 10:45", "Korekta zaświadczenia o zapłaconych odsetkach",
            """
            Dzień dobry,

            w zaświadczeniu o zapłaconych odsetkach od kredytu brakuje jednego miesiąca (sierpnia 2026), przez co kwota do odliczenia jest zaniżona. Proszę o wystawienie poprawionego zaświadczenia na PESEL {pesel}.

            Anna Testowa
            """),
        new(19, "jan", "karta", "normalny", "2026-12-09 19:05", "Odrzucona reklamacja transakcji kartą w sklepie internetowym",
            """
            Dzień dobry,

            Contoso Sklep sp. z o.o. nie dostarczył towaru, który zamówiłem za 249,00 zł, a bank odrzucił moją reklamację transakcji kartą bez uzasadnienia. Proszę o ponowne rozpatrzenie sprawy.

            Można dzwonić pod {tel}.

            Jan Przykładowy
            """),
        new(20, "fabrikam", "kredyt", "normalny", "2026-12-10 12:30", "Prośba o harmonogram kredytu obrotowego",
            """
            Dzień dobry,

            prosimy o przesłanie aktualnego harmonogramu spłaty kredytu obrotowego dla spółki Fabrikam sp. z o.o. (NIP {nip}). Raty spłacamy z rachunku {ibanzwarty}; ostatnio pojawiły się wątpliwości co do ich wysokości.

            Kontakt: {tel}.

            Anna Testowa
            Fabrikam sp. z o.o.
            """),
    ];
}
