using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace AzureClub.Generator;

/// <summary>
/// PDFsharp wstawia losowe wartości: prefiks nazwy podzbioru czcionki, UUID-y XMP i identyfikator /ID w trailerze.
/// Zastępujemy je wartościami wyliczonymi z treści pliku (ta sama długość, więc tablica xref pozostaje poprawna),
/// dzięki czemu kolejne uruchomienia generatora dają identyczne bajty.
/// </summary>
internal static partial class DeterministicPdf
{
    public static byte[] Normalize(byte[] pdf)
    {
        var text = Encoding.Latin1.GetString(pdf);
        text = FontPrefix().Replace(text, "AAAAAA+DejaVu");
        text = Uuid().Replace(text, "uuid:00000000-0000-4000-8000-000000000000");
        text = DocumentId().Replace(text, "/ID[<" + new string('0', 32) + "><" + new string('0', 32) + ">]");

        var digest = Convert.ToHexString(SHA256.HashData(Encoding.Latin1.GetBytes(text)))[..32];
        var guid = new Guid(Convert.FromHexString(digest)).ToString();
        var number = 0;
        text = Uuid().Replace(text, _ => $"uuid:{guid[..^1]}{number++}");
        text = DocumentId().Replace(text, $"/ID[<{digest}><{digest}>]");
        return Encoding.Latin1.GetBytes(text);
    }

    [GeneratedRegex(@"[A-Z]{6}\+DejaVu")]
    private static partial Regex FontPrefix();

    [GeneratedRegex(@"uuid:[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}")]
    private static partial Regex Uuid();

    [GeneratedRegex(@"/ID\[<[0-9A-Fa-f]{32}><[0-9A-Fa-f]{32}>\]")]
    private static partial Regex DocumentId();
}
