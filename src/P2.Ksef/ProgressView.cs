using System.Globalization;
using Spectre.Console;

namespace P2.Ksef;

/// <summary>Postęp przebiegu w konsoli: tabela na żywo (Spectre.Console <c>Live</c>) albo, przy przekierowanym wyjściu, zwykłe logi liniowe.</summary>
public interface IProgressView
{
    Task<IReadOnlyList<KsefInvoiceResult>> RunAsync(Orchestrator orchestrator, IReadOnlyList<Invoice> invoices, CancellationToken ct);
}

public static class ProgressView
{
    /// <summary>Tabela na żywo tylko w interaktywnej konsoli; w pliku lub potoku nie da się jej bezpiecznie rysować.</summary>
    public static IProgressView Select(bool forceLogs, IAnsiConsole? console = null)
    {
        console ??= AnsiConsole.Console;
        var interactive = !forceLogs && !Console.IsOutputRedirected && console.Profile.Capabilities.Interactive;
        return interactive ? new LiveTableView(console) : new LineLogView(Console.Out);
    }
}

public sealed class LineLogView(TextWriter output) : IProgressView
{
    private readonly object _lock = new();

    public async Task<IReadOnlyList<KsefInvoiceResult>> RunAsync(Orchestrator orchestrator, IReadOnlyList<Invoice> invoices, CancellationToken ct)
    {
        orchestrator.Progress += Write;
        try
        {
            return await orchestrator.ProcessAsync(invoices, ct);
        }
        finally
        {
            orchestrator.Progress -= Write;
        }
    }

    internal static string Line(InvoiceProgress p, DateTimeOffset time)
    {
        var start = FormattableString.Invariant($"[{time:HH:mm:ss}] {p.Invoice.Number} {p.Invoice.Seller.Name}");
        if (p.Result is not { } w) return start + ": start";
        var reason = w.Outcome == InvoiceOutcome.Queued && w.Reasons.Count > 0 ? " — " + w.Reasons[0] : "";
        return FormattableString.Invariant($"{start}: {KsefResults.Route(w.Route)} → {KsefResults.Outcome(w.Outcome)} ({w.Duration.TotalSeconds:0.0} s){reason}");
    }

    private void Write(InvoiceProgress progress)
    {
        // Linie „start” tylko dla agenta byłyby szumem: początek przetwarzania regułowego trwa mikrosekundy.
        if (progress.Stage == InvoiceStage.InProgress) return;
        lock (_lock) output.WriteLine(Line(progress, DateTimeOffset.Now));
    }
}

public sealed class LiveTableView(IAnsiConsole console) : IProgressView
{
    private sealed record Row(Invoice Invoice, KsefInvoiceResult? Result, DateTimeOffset Start);

    private readonly object _lock = new();
    private readonly List<Row> _rows = [];

    public async Task<IReadOnlyList<KsefInvoiceResult>> RunAsync(Orchestrator orchestrator, IReadOnlyList<Invoice> invoices, CancellationToken ct)
    {
        IReadOnlyList<KsefInvoiceResult> results = [];
        await console.Live(Build(invoices.Count))
            .AutoClear(false)
            .Overflow(VerticalOverflow.Ellipsis)
            .Cropping(VerticalOverflowCropping.Top)
            .StartAsync(async context =>
            {
                void Update(InvoiceProgress p)
                {
                    lock (_lock)
                    {
                        var index = _rows.FindIndex(w => w.Invoice.Number == p.Invoice.Number);
                        if (index < 0) _rows.Add(new Row(p.Invoice, p.Result, DateTimeOffset.Now));
                        else _rows[index] = _rows[index] with { Result = p.Result };
                        context.UpdateTarget(Build(invoices.Count));
                        context.Refresh();
                    }
                }

                orchestrator.Progress += Update;
                try
                {
                    results = await orchestrator.ProcessAsync(invoices, ct);
                }
                finally
                {
                    orchestrator.Progress -= Update;
                }
            });
        return results;
    }

    private Table Build(int total)
    {
        var done = _rows.Count(w => w.Result is not null);
        var table = new Table()
            .RoundedBorder()
            .Title($"Faktury z KSeF — {done}/{total}")
            .AddColumn("Numer")
            .AddColumn("Dostawca")
            .AddColumn("Ścieżka")
            .AddColumn("Status")
            .AddColumn(new TableColumn("Czas").RightAligned());

        foreach (var w in _rows)
        {
            table.AddRow(
                Markup.Escape(w.Invoice.Number),
                Markup.Escape(w.Invoice.Seller.Name),
                w.Result is null ? "…" : KsefResults.Route(w.Result.Route),
                Status(w.Result),
                w.Result is null
                    ? (DateTimeOffset.Now - w.Start).TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s"
                    : w.Result.Duration.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s");
        }
        return table;
    }

    private static string Status(KsefInvoiceResult? w) => w switch
    {
        null => "[yellow]w toku[/]",
        { Outcome: InvoiceOutcome.Accepted } => "[green]akceptacja zbiorcza[/]",
        _ => "[red]kolejka księgowej[/]",
    };
}
