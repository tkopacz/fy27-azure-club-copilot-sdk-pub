using System.Text;
using AzureClub.Shared;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;

namespace AzureClub.Generator;

/// <summary>
/// PDF z warstwą tekstową (PDFsharp, kodowanie Unicode, osadzona czcionka DejaVu Sans z <c>dane/Generator/fonty</c>)
/// i plik .md z podziałem na strony (<c>&lt;!-- strona N --&gt;</c>), z którego czyta <c>read_doc</c>.
/// </summary>
internal static class CreditPdf
{
    private const double PageWidth = 595; // A4 w punktach
    private const double PageHeight = 842;
    private const double Margin = 56;
    private const double LineSpacing = 17;

    private static readonly DateTime DocumentDate = new(2026, 9, 14, 9, 0, 0, DateTimeKind.Utc);

    public static string FontPath => Path.Combine(Repo.Root, "dane", "Generator", "fonty", "DejaVuSans.ttf");

    public static byte[] Pdf(CreditDocument document)
    {
        EmbeddedFonts.Install(FontPath);
        LoadLicense();
        var options = new XPdfFontOptions(PdfFontEncoding.Unicode);
        var regular = new XFont(EmbeddedFonts.Family, 10.5, XFontStyleEx.Regular, options);
        var title = new XFont(EmbeddedFonts.Family, 14, XFontStyleEx.Regular, options);
        var footer = new XFont(EmbeddedFonts.Family, 8, XFontStyleEx.Regular, options);

        using var pdf = new PdfDocument();
        pdf.Info.Title = document.Name;
        pdf.Info.Author = "Contoso Bank S.A. (dane syntetyczne)";
        pdf.Info.Subject = $"Wniosek {CreditContent.ApplicationId}, dokument {document.Id}";
        pdf.Info.Creator = "AzureClub.Generator";
        pdf.Info.CreationDate = DocumentDate;
        pdf.Info.ModificationDate = DocumentDate;

        for (var number = 0; number < document.Pages.Count; number++)
        {
            var page = pdf.AddPage();
            page.Width = XUnit.FromPoint(PageWidth);
            page.Height = XUnit.FromPoint(PageHeight);
            using var gfx = XGraphics.FromPdfPage(page);

            var y = Margin;
            foreach (var line in document.Pages[number].ReplaceLineEndings("\n").Split('\n'))
            {
                var heading = line.StartsWith("# ", StringComparison.Ordinal);
                var font = heading ? title : regular;
                var text = heading ? line[2..] : line;
                foreach (var row in Wrap(gfx, text, font, PageWidth - 2 * Margin))
                {
                    gfx.DrawString(row, font, XBrushes.Black, new XPoint(Margin, y), XStringFormats.TopLeft);
                    y += heading ? LineSpacing + 6 : LineSpacing;
                }
            }

            gfx.DrawString($"Dokument syntetyczny — dane fikcyjne • {document.Id} • strona {number + 1} z {document.Pages.Count}",
                footer, XBrushes.Gray, new XPoint(Margin, PageHeight - 40), XStringFormats.TopLeft);
        }

        using var stream = new MemoryStream();
        pdf.Save(stream, closeStream: false);
        return MakeDeterministic(stream.ToArray());
    }

    public static string Markdown(CreditDocument document)
    {
        var text = new StringBuilder();
        text.Append($"<!-- dokument: {document.Id}; plik: {document.FileName}; stron: {document.Pages.Count} -->\n");
        for (var number = 0; number < document.Pages.Count; number++)
        {
            text.Append($"\n<!-- strona {number + 1} -->\n");
            text.Append(document.Pages[number].ReplaceLineEndings("\n").TrimEnd()).Append('\n');
        }
        return text.ToString();
    }

    private static IEnumerable<string> Wrap(XGraphics gfx, string text, XFont font, double width)
    {
        if (text.Length == 0 || gfx.MeasureString(text, font).Width <= width)
        {
            yield return text;
            yield break;
        }

        var row = new StringBuilder();
        foreach (var word in text.Split(' '))
        {
            var candidate = row.Length == 0 ? word : row + " " + word;
            if (row.Length > 0 && gfx.MeasureString(candidate, font).Width > width)
            {
                yield return row.ToString();
                row.Clear();
                row.Append(word);
            }
            else
            {
                row.Clear();
                row.Append(candidate);
            }
        }
        if (row.Length > 0) yield return row.ToString();
    }

    // PDFsharp 6.5.0 jest wydawany na licencji AGPL-3.0 lub komercyjnej (wersje ≤ 6.2.4 były MIT) i bez załadowania licencji
    // rzuca PdfSharpLicenseException. Generator to narzędzie deweloperskie repozytorium (nie jest dystrybuowane ani udostępniane
    // przez sieć), więc ładujemy licencję AGPL; alternatywa: przypiąć 6.2.4 (MIT) w Directory.Packages.props i usunąć to wywołanie.
    private static void LoadLicense() => PdfSharp.PdfSharpLicense.SetAgplLicense();

    // PDFsharp zapisuje losowy identyfikator dokumentu (/ID) i losowy prefiks nazwy podzbioru czcionki;
    // zastępujemy je stałymi wartościami o tej samej długości, aby plik był bajt w bajt powtarzalny.
    private static byte[] MakeDeterministic(byte[] pdf) => DeterministicPdf.Normalize(pdf);

    private sealed class EmbeddedFonts : IFontResolver
    {
        public const string Family = "DejaVu Sans";
        private const string FaceName = "DejaVuSans#regular";
        private static string? _path;
        private static byte[]? _bytes;

        public static void Install(string path)
        {
            if (_path is not null) return;
            if (!File.Exists(path))
                throw new FileNotFoundException($"Brak osadzanej czcionki DejaVu Sans: {path}", path);
            _path = path;
            GlobalFontSettings.FontResolver = new EmbeddedFonts();
        }

        public FontResolverInfo? ResolveTypeface(string familyName, bool isBold, bool isItalic) =>
            string.Equals(familyName, Family, StringComparison.OrdinalIgnoreCase) ? new FontResolverInfo(FaceName) : null;

        public byte[]? GetFont(string faceName) =>
            faceName == FaceName ? _bytes ??= File.ReadAllBytes(_path!) : null;
    }
}
