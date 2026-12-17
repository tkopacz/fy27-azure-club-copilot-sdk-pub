using System.Text.Json;
using System.Text.Json.Serialization;
using AzureClub.Shared;

namespace AzureClub.Generator;

/// <summary>Zestaw danych przykładu 3 (klienci, zamówienia, baza wiedzy, konsultant L2) – wszystko fikcyjne, e-maile w domenie example.com.</summary>
public static class TicketsData
{
    private sealed record CustomerRow(
        string Id,
        [property: JsonPropertyName("imie")] string FirstName,
        [property: JsonPropertyName("nazwisko")] string LastName,
        string Email,
        [property: JsonPropertyName("telefon")] string Phone,
        string Tenant);

    private sealed record OrderRow(
        int Id,
        [property: JsonPropertyName("klientId")] string CustomerId,
        [property: JsonPropertyName("opis")] string Description,
        string Status,
        [property: JsonPropertyName("dataZamowienia")] string OrderDate,
        [property: JsonPropertyName("dataDostawy")] string? DeliveryDate,
        [property: JsonPropertyName("kwota")] decimal Amount,
        [property: JsonPropertyName("kurier")] string Courier,
        [property: JsonPropertyName("uwagi")] string? Notes);

    private sealed record ArticleRow(
        string Id,
        [property: JsonPropertyName("tytul")] string Title,
        [property: JsonPropertyName("tresc")] string Content,
        [property: JsonPropertyName("slowaKluczowe")] string[] Keywords);

    private sealed record ConsultantRow(
        string Id,
        [property: JsonPropertyName("nazwa")] string Name,
        [property: JsonPropertyName("rola")] string Role,
        [property: JsonPropertyName("tokenAhp")] string AhpToken);

    public static void Generate(GeneratorContext context)
    {
        var random = context.NewRandom("zgloszenia");

        CustomerRow Customer(string id, string firstName, string lastName) =>
            new(id, firstName, lastName, SyntheticData.Email(firstName, lastName), SyntheticData.Phone(random), "contoso");

        List<CustomerRow> customers = [Customer("anna", "Anna", "Testowa"), Customer("piotr", "Piotr", "Próbny")];

        List<OrderRow> orders =
        [
            new(4711, "anna", "Słuchawki bezprzewodowe Contoso Sound X2", "dostarczone", "2026-12-01", "2026-12-05", 349.00m, "Northwind Logistyka", "Klientka zgłasza uszkodzone opakowanie i pęknięty pałąk."),
            new(4712, "anna", "Ładowarka sieciowa USB-C 65 W", "w_drodze", "2026-12-09", null, 119.90m, "Northwind Logistyka", null),
            new(5120, "piotr", "Klawiatura mechaniczna Contoso Keys K1", "dostarczone", "2026-11-28", "2026-12-02", 289.00m, "Tailspin Kurier", null),
        ];

        List<ArticleRow> knowledgeBase =
        [
            new("KB-01", "Zwrot uszkodzonej przesyłki",
                "Jeśli przesyłka dotarła uszkodzona, klient może zwrócić towar bez podawania innej przyczyny. Wystarczy zgłosić szkodę w ciągu 14 dni od dostawy, najlepiej ze zdjęciem opakowania. Po zarejestrowaniu zwrotu klient otrzymuje numer RMA i bezpłatną etykietę kurierską; środki wracają po przyjęciu towaru w magazynie.",
                ["zwrot", "uszkodzona", "przesyłka", "szkoda", "opakowanie", "RMA"]),
            new("KB-02", "Zwrot towaru w ciągu 30 dni",
                "Konsument może zwrócić nieużywany towar w ciągu 30 dni od dostawy. Towar powinien być kompletny, w oryginalnym opakowaniu. Zwrot rejestruje się w koncie klienta lub przez obsługę; koszt odesłania pokrywa Contoso Sklep.",
                ["zwrot", "30 dni", "odesłanie", "konsument"]),
            new("KB-03", "Reklamacja towaru wadliwego",
                "Reklamację można złożyć w ciągu 24 miesięcy od zakupu. Do zgłoszenia dołączamy opis wady oraz numer zamówienia. Odpowiedź na reklamację wysyłamy w ciągu 14 dni; wadliwy towar naprawiamy, wymieniamy albo zwracamy pieniądze.",
                ["reklamacja", "wada", "naprawa", "gwarancja", "24 miesiące"]),
            new("KB-04", "Terminy dostaw",
                "Zamówienia opłacone do godziny 14:00 wysyłamy tego samego dnia roboczego. Dostawa kurierem trwa zwykle 1–3 dni robocze, dostawa do punktu odbioru 2–4 dni robocze. W okresie przedświątecznym terminy mogą się wydłużyć o jeden dzień.",
                ["dostawa", "termin", "wysyłka", "kurier", "dni robocze"]),
            new("KB-05", "Śledzenie przesyłki",
                "Numer przesyłki jest dostępny w szczegółach zamówienia po nadaniu paczki. Status przesyłki można sprawdzić na stronie kuriera; jeśli przesyłka nie rusza się dłużej niż 3 dni robocze, obsługa uruchamia poszukiwanie u przewoźnika.",
                ["śledzenie", "przesyłka", "status", "kurier", "numer przesyłki"]),
            new("KB-06", "Termin zwrotu pieniędzy",
                "Pieniądze zwracamy tą samą metodą, którą klient zapłacił, w ciągu 14 dni od przyjęcia zwróconego towaru do magazynu. Przy płatności kartą zwrot księguje się zwykle w 3–5 dni roboczych, przy przelewie – w 1–2 dni robocze.",
                ["zwrot pieniędzy", "płatność", "termin", "księgowanie", "karta"]),
            new("KB-07", "Wymiana towaru na inny egzemplarz",
                "Zamiast zwrotu pieniędzy klient może poprosić o wymianę na ten sam model albo na produkt o tej samej wartości. Wymiana jest możliwa po przyjęciu zwrotu; nowy egzemplarz wysyłamy po zarejestrowaniu zwrotu w systemie.",
                ["wymiana", "egzemplarz", "model", "zwrot"]),
            new("KB-08", "Gwarancja producenta",
                "Większość elektroniki w Contoso Sklep ma 24 miesiące gwarancji producenta. Gwarancja nie wyłącza uprawnień z tytułu rękojmi. Serwis gwarancyjny przyjmuje urządzenia po okazaniu numeru zamówienia lub faktury.",
                ["gwarancja", "serwis", "producent", "rękojmia"]),
            new("KB-09", "Odbiór w punkcie odbioru",
                "Paczkę z punktu odbioru można odebrać przez 7 dni od awizo. Do odbioru potrzebny jest kod z wiadomości i dokument tożsamości. Po upływie terminu paczka wraca do magazynu, a zamówienie jest zwracane z kosztem wysyłki.",
                ["punkt odbioru", "awizo", "odbiór", "paczka"]),
            new("KB-10", "Faktury i korekty",
                "Fakturę wystawiamy na życzenie klienta w ciągu 7 dni od zakupu, a po zarejestrowaniu zwrotu wystawiamy fakturę korygującą. Dokumenty są dostępne w koncie klienta w formacie PDF.",
                ["faktura", "korekta", "dokument", "zwrot"]),
        ];

        List<ConsultantRow> consultants =
        [
            new("konsultant-l2", "Konsultant drugiej linii", "L2",
                "Wartość tokenu AHP pochodzi wyłącznie z konfiguracji lokalnej (Ahp:Token w appsettings.Local.json albo zmienna P3__Ahp__Token); w repozytorium nie ma sekretu."),
        ];

        Write(context, "klienci.json", customers);
        Write(context, "zamowienia.json", orders);
        Write(context, "baza-wiedzy.json", knowledgeBase);
        Write(context, "konsultanci.json", consultants);

        Console.WriteLine($"  zgloszenia: {customers.Count} klientów, {orders.Count} zamówienia, {knowledgeBase.Count} artykułów KB, {consultants.Count} konsultant L2");
    }

    private static void Write<T>(GeneratorContext context, string file, T content) =>
        context.Write("zgloszenia/" + file, JsonSerializer.Serialize(content, Json.IndentedOptions) + "\n");
}
