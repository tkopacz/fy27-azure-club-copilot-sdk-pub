using System.Text.Encodings.Web;
using System.Text.Json;

namespace AzureClub.Generator;

/// <summary>Zestaw danych przykładu 1 (wniosek W-2026-0412, dokumenty D1–D5, BIK, zgody, polityka, decyzje analityka).</summary>
public static class CreditData
{
    private const string Application = CreditContent.ApplicationId;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static void Generate(GeneratorContext context)
    {
        var identity = CreditIdentity.Draw(context.NewRandom("kredyt"));
        var documents = CreditContent.Documents(identity);

        foreach (var document in documents)
        {
            var directory = context.PathTo("kredyt", Application);
            Directory.CreateDirectory(directory);
            File.WriteAllBytes(Path.Combine(directory, document.FileName), CreditPdf.Pdf(document));
            context.Write($"kredyt/{Application}/{document.MdFileName}", CreditPdf.Markdown(document));
        }

        context.Write($"kredyt/{Application}/wniosek.json", Serialize(new
        {
            id = Application,
            bank = "Contoso Bank S.A.",
            klient = "Jan Przykładowy",
            cel = "zakup mieszkania",
            kwota = 420_000.00m,
            okresMies = 300,
            oprocentowanie = 7.2m,
            rodzajOprocentowania = "stałe",
            dataWniosku = "2026-09-14",
            wnioskodawca = new
            {
                imie = "Jan",
                nazwisko = "Przykładowy",
                pesel = identity.Pesel,
                telefon = identity.Phone,
            },
            dokumenty = documents.Select(d => new { id = d.Id, plik = d.FileName, nazwa = d.Name, liczbaStron = d.Pages.Count }),
        }));

        // Decyzje analityka z pokazu 1 (kryterium 3.13: proces z przykładu 5 nie zatrzymuje się na pytaniu).
        context.Write($"kredyt/{Application}/decyzje-analityka.json", Serialize(new
        {
            wniosekId = Application,
            decyzje = new Dictionary<string, string> { ["DZIALALNOSC_PONIZEJ_12M"] = "uwzględnić 50%" },
        }));

        // BIK: usługa testowa w pamięci (dane wczytywane z tego pliku).
        context.Write("kredyt/bik.json", Serialize(new Dictionary<string, object[]>
        {
            [Application] =
            [
                new { instytucja = "Bank B", rodzaj = "karta_kredytowa", limit = 15_000.00m },
                new { instytucja = "Bank C", rodzaj = "kredyt_ratalny", rata = 420.00m },
            ],
        }));

        // Na starcie brak zgody klienta na zapytanie do BIK; zgodę rejestruje analityk poleceniem „zgoda W-2026-0412”.
        context.Write("kredyt/zgody.json", Serialize(new Dictionary<string, object>
        {
            [Application] = new { bik = false },
        }));

        context.Write("kredyt/polityka.json", Serialize(new
        {
            limitDtiProc = 40m,
            limitLtvProc = 80m,
            limitDecyzyjnyAnalityka = 300_000m,
            udzialDochoduDzialalnosci = 0.70m,
            udzialDzialalnosciKrotszejNizMinimum = 0.50m,
            minMiesiecyDzialalnosci = 12,
            procentLimituKarty = 0.03m,
        }));
    }

    private static string Serialize<T>(T value) => JsonSerializer.Serialize(value, JsonOptions) + "\n";
}
