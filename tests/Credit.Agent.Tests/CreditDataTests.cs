using AzureClub.Generator;
using AzureClub.Shared;

namespace AzureClub.Credit.Agent.Tests;

public sealed class CreditDataTests : IDisposable
{
    private const string ApplicationId = "W-2026-0412";
    private readonly string _directory = Repo.Out("testy", "kredyt-dane", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    private string Generate(string subdirectory, int seed = 20261217)
    {
        var directory = Path.Combine(_directory, subdirectory);
        CreditData.Generate(new GeneratorContext(seed, directory));
        return Path.Combine(directory, "kredyt");
    }

    private static string Md(string directory, string file) => File.ReadAllText(Path.Combine(directory, ApplicationId, file));

    [Fact]
    public void Repeated_runs_produce_identical_bytes_of_all_files()
    {
        var a = Generate("a");
        var b = Generate("b");

        var files = Directory.GetFiles(a, "*", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(a, p)).Order().ToList();
        files.ShouldContain($@"{ApplicationId}\zaswiadczenie-o-zarobkach.pdf");
        foreach (var file in files)
            File.ReadAllBytes(Path.Combine(b, file)).ShouldBe(File.ReadAllBytes(Path.Combine(a, file)), file);
    }

    [Fact]
    public void Generated_data_matches_dane_directory_in_repository()
    {
        var generated = Generate("repo");
        var repository = Repo.Data("kredyt");

        foreach (var file in Directory.GetFiles(generated, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(generated, file);
            var inRepo = Path.Combine(repository, relative);
            // zgody.json w repozytorium to wyłącznie stan początkowy (P1 pracuje na kopii w out/);
            // core.autocrlf może zamienić LF na CRLF w plikach tekstowych po klonowaniu.
            if (file.EndsWith(".pdf", StringComparison.Ordinal))
                File.ReadAllBytes(inRepo).ShouldBe(File.ReadAllBytes(file), relative);
            else
                File.ReadAllText(inRepo).ReplaceLineEndings("\n").ShouldBe(File.ReadAllText(file), relative);
        }
    }

    [Theory]
    [InlineData("zaswiadczenie-o-zarobkach", 2)]
    [InlineData("wyciag-bank-a-2026-09-11", 4)]
    [InlineData("ceidg-wpis", 1)]
    [InlineData("umowa-karty-bank-a", 2)]
    [InlineData("operat-szacunkowy", 3)]
    public void Document_has_as_many_pages_in_pdf_and_md_as_in_specification(string name, int pages)
    {
        var directory = Generate("strony");

        PdfText.Pages(File.ReadAllBytes(Path.Combine(directory, ApplicationId, name + ".pdf"))).Count.ShouldBe(pages);
        System.Text.RegularExpressions.Regex.Matches(Md(directory, name + ".md"), @"<!-- strona \d+ -->").Count.ShouldBe(pages);
    }

    [Theory]
    [InlineData("zaswiadczenie-o-zarobkach", 1, "umowa o pracę na czas nieokreślony od 1.03.2019")]
    [InlineData("zaswiadczenie-o-zarobkach", 2, "Średnie wynagrodzenie netto z ostatnich 3 miesięcy: 8 240,15 zł")]
    [InlineData("wyciag-bank-a-2026-09-11", 1, "Wingtip IT sp. z o.o. — wynagrodzenie | wpływ 8 240,15 zł")]
    [InlineData("wyciag-bank-a-2026-09-11", 2, "Fabrikam sp. z o.o. — zapłata za fakturę | wpływ 6 000,00 zł")]
    [InlineData("wyciag-bank-a-2026-09-11", 3, "Northwind Leasing — rata leasingowa | obciążenie 1 180,00 zł")]
    [InlineData("wyciag-bank-a-2026-09-11", 4, "Fabrikam sp. z o.o. — zapłata za fakturę | wpływ 6 000,00 zł")]
    [InlineData("ceidg-wpis", 1, "Data rozpoczęcia działalności: 2.03.2026")]
    [InlineData("umowa-karty-bank-a", 1, "Limit karty kredytowej: 8 000,00 zł")]
    [InlineData("operat-szacunkowy", 3, "Wartość rynkowa lokalu: 560 000 zł")]
    public void Key_content_appears_verbatim_on_given_page_in_md_and_pdf_text_layer(string name, int page, string phrase)
    {
        var directory = Generate("tresc");

        var md = Md(directory, name + ".md");
        var mdPage = md.Split($"<!-- strona {page} -->")[1].Split("<!-- strona ")[0];
        mdPage.ShouldContain(phrase);

        var pdfPages = PdfText.Pages(File.ReadAllBytes(Path.Combine(directory, ApplicationId, name + ".pdf")));
        pdfPages[page - 1].ShouldContain(phrase);
    }

    [Fact]
    public void Statement_has_invoice_inflow_and_lease_installment_in_each_of_four_months()
    {
        var md = Md(Generate("wyciag"), "wyciag-bank-a-2026-09-11.md");

        System.Text.RegularExpressions.Regex.Matches(md, @"Fabrikam sp\. z o\.o\. — zapłata za fakturę \| wpływ 6 000,00 zł").Count.ShouldBe(4);
        System.Text.RegularExpressions.Regex.Matches(md, @"Northwind Leasing — rata leasingowa \| obciążenie 1 180,00 zł").Count.ShouldBe(4);
        System.Text.RegularExpressions.Regex.Matches(md, @"Wingtip IT sp\. z o\.o\. — wynagrodzenie \| wpływ 8 240,15 zł").Count.ShouldBe(4);
    }

    [Fact]
    public void Pdf_embeds_font_and_has_polish_characters_in_text_layer()
    {
        var directory = Generate("znaki");
        var bytes = File.ReadAllBytes(Path.Combine(directory, ApplicationId, "operat-szacunkowy.pdf"));

        var header = System.Text.Encoding.Latin1.GetString(bytes);
        header.ShouldContain("/FontFile2");
        header.ShouldContain("/ToUnicode");
        PdfText.Pages(bytes)[0].ShouldContain("Rzeczoznawca majątkowy: Piotr Próbny");
        PdfText.Pages(bytes)[2].ShouldContain("pięćset sześćdziesiąt tysięcy złotych");
    }

    [Fact]
    public void Helper_files_have_expected_initial_values()
    {
        var directory = Generate("json");

        File.ReadAllText(Path.Combine(directory, "zgody.json")).ShouldContain("\"bik\": false");
        File.ReadAllText(Path.Combine(directory, "bik.json")).ShouldContain("15000");
        File.ReadAllText(Path.Combine(directory, "bik.json")).ShouldContain("420");
        File.ReadAllText(Path.Combine(directory, ApplicationId, "decyzje-analityka.json")).ShouldContain("uwzględnić 50%");
        File.ReadAllText(Path.Combine(directory, ApplicationId, "wniosek.json")).ShouldContain("\"kwota\": 420000");
    }
}
