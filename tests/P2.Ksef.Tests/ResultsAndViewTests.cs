using System.Text.Json;
using Spectre.Console;

namespace P2.Ksef.Tests;

[Collection("Telemetry")]
public class ResultsAndViewTests
{
    private static async Task<(IReadOnlyList<KsefInvoiceResult> Results, Orchestrator Orchestrator, IReadOnlyList<Invoice> Invoices)> Run(IProgressView view)
    {
        var invoices = TestData.Ksef.LoadInbox();
        var orchestrator = new Orchestrator(TestData.Ksef, new FakeSessionFactory(), TestData.Options());
        return (await view.RunAsync(orchestrator, invoices, CancellationToken.None), orchestrator, invoices);
    }

    private static string WorkingDirectory() =>
        Path.Combine(AppContext.BaseDirectory, "wyniki-testow", Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task Save_creates_jsonl_with_line_per_invoice_and_report_with_summary()
    {
        var (results, orchestrator, _) = await Run(new LineLogView(new StringWriter()));
        var summary = RunSummary.From(results, orchestrator.Sessions, TimeSpan.FromSeconds(3));
        var directory = WorkingDirectory();

        await KsefResults.SaveAsync(directory, results, summary);

        var lines = await File.ReadAllLinesAsync(Path.Combine(directory, "dekretacje.jsonl"));
        lines.Length.ShouldBe(40);
        var first = JsonDocument.Parse(lines[0]).RootElement;
        first.GetProperty("numer").GetString().ShouldBe("FA/2026/11/0140");
        first.GetProperty("sciezka").GetString().ShouldBe("regula");
        first.GetProperty("wynik").GetString().ShouldBe("zaakceptowana");
        first.GetProperty("dekretacja").GetProperty("pozycje").GetArrayLength().ShouldBeGreaterThan(0);

        var report = await File.ReadAllTextAsync(Path.Combine(directory, "raport.md"));
        report.ShouldContain("| Ścieżka: reguła (bez modelu) | 27 |");
        report.ShouldContain("| Ścieżka: agent | 12 |");
        report.ShouldContain("| Akceptacja zbiorcza | 38 |");
        report.ShouldContain("| Sesje: utworzone / zamknięte / otwarte | 12 / 12 / 0 |");
        report.ShouldContain("FA/2026/11/0163");
        report.ShouldContain("niezgodność sum na fakturze");
    }

    [Fact]
    public async Task Line_logs_write_one_line_per_finished_invoice()
    {
        var output = new StringWriter();

        await Run(new LineLogView(output));

        var lines = output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        lines.Length.ShouldBe(40);
        lines.ShouldContain(l => l.Contains("FA/2026/11/0140") && l.Contains("reguła → akceptacja zbiorcza"));
        lines.ShouldContain(l => l.Contains("FA/2026/11/0157") && l.Contains("kolejka księgowej"));
    }

    [Fact]
    public async Task Live_table_ends_with_all_rows()
    {
        var output = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.Yes,
            ColorSystem = ColorSystemSupport.NoColors,
            Interactive = InteractionSupport.Yes,
            Out = new AnsiConsoleOutput(output),
        });
        console.Profile.Width = 140;
        console.Profile.Height = 100;

        await Run(new LiveTableView(console));

        var text = output.ToString();
        text.ShouldContain("Faktury z KSeF — 40/40");
        text.ShouldContain("FA/2026/11/0147");
        text.ShouldContain("akceptacja zbiorcza");
    }

    [Fact]
    public void Forced_logs_return_line_view()
    {
        ProgressView.Select(forceLogs: true).ShouldBeOfType<LineLogView>();
    }
}
