using System.Globalization;
using AzureClub.Credit.Agent;
using AzureClub.Credit.Domain;
using Spectre.Console;

namespace AzureClub.P1.Credit;

/// <summary>Prezentacja w konsoli: nagłówek wniosku, fakty z cytatami, scoring, niezgodności, propozycja i „Decyzja: analityk”.</summary>
internal static class ResultPresenter
{
    private static readonly CultureInfo Pl = CultureInfo.GetCultureInfo("pl-PL");

    public static string Pln(decimal amount) => amount.ToString("N2", Pl) + " zł";

    /// <summary>Ścieżka względem bieżącego katalogu, jeśli leży w jego obrębie (krótsza w konsoli).</summary>
    public static string DisplayPath(string path)
    {
        var relative = Path.GetRelativePath(Directory.GetCurrentDirectory(), path);
        return relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative) ? path : relative;
    }

    public static string Percent(decimal percentagePoints) => percentagePoints.ToString("0.0", Pl) + "%";

    public static void Header(IAnsiConsole console, LoanApplication application)
    {
        var table = new Table().Border(TableBorder.None).HideHeaders().AddColumn("").AddColumn("");
        table.AddRow("[grey]Klient[/]", Markup.Escape(application.Customer));
        table.AddRow("[grey]Cel[/]", Markup.Escape(application.Purpose));
        table.AddRow("[grey]Kwota[/]", Pln(application.Amount));
        table.AddRow("[grey]Okres[/]", $"{application.TermMonths} mies.");
        table.AddRow("[grey]Oprocentowanie[/]", $"{application.InterestRate.ToString("0.0#", Pl)}% ({Markup.Escape(application.InterestRateType)})");
        table.AddRow("[grey]Data wniosku[/]", application.ApplicationDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

        console.Write(new Panel(table)
            .Header($"[bold]Wniosek kredytowy {Markup.Escape(application.Id)}[/]")
            .Border(BoxBorder.Rounded));
        console.MarkupLine("[grey]Dane syntetyczne: żadne dane nie dotyczą prawdziwych osób.[/]");
    }

    public static void Show(IAnsiConsole console, Recommendation recommendation, int turnNumber)
    {
        console.WriteLine();
        console.Write(new Rule($"[bold]Rekomendacja — tura {turnNumber}[/]").LeftJustified());

        var facts = new Table().Border(TableBorder.Rounded).Title("Fakty z dokumentów (z dosłownymi cytatami)")
            .AddColumn("Rodzaj").AddColumn("Opis").AddColumn(new TableColumn("Kwota").RightAligned())
            .AddColumn("Źródło").AddColumn("Cytat");
        foreach (var fact in recommendation.Facts)
        {
            facts.AddRow(
                Markup.Escape(fact.Kind),
                Markup.Escape(fact.Description),
                fact.Amount is { } amount ? Pln(amount) : "—",
                $"{Markup.Escape(fact.Source.DocId)}, str. {fact.Source.Page}",
                Markup.Escape(fact.Source.Quote));
        }

        console.Write(facts);
        console.Write(ScoringTable(recommendation.RequestedScoring, recommendation.AlternativeScoring));

        List(console, "Niezgodności z polityką", recommendation.PolicyViolations, "red");
        List(console, "Pytania i decyzje analityka", recommendation.AnalystQuestionsAndDecisions, "yellow");

        console.Write(new Panel(new Rows(
                new Markup($"[bold]{Markup.Escape(recommendation.Proposal)}[/]"),
                new Markup(Markup.Escape(recommendation.Justification))))
            .Header("Propozycja agenta")
            .Border(BoxBorder.Rounded));
        console.MarkupLine($"Decyzja: [bold]{Markup.Escape(recommendation.DecisionBelongsTo)}[/]");
    }

    public static Table ScoringTable(ScoringResult requested, ScoringResult? alternative)
    {
        var table = new Table().Border(TableBorder.Rounded).Title("Scoring (wynik narzędzia credit_score, liczy kod C#)")
            .AddColumn("Pozycja").AddColumn(new TableColumn("Kwota wnioskowana").RightAligned());
        if (alternative is not null) table.AddColumn(new TableColumn("Kwota alternatywna").RightAligned());

        void Row(string name, Func<ScoringResult, string> value)
        {
            var cells = new List<string> { name, value(requested) };
            if (alternative is not null) cells.Add(value(alternative));
            table.AddRow([.. cells]);
        }

        Row("Kwota kredytu", s => Pln(s.Amount));
        Row("Rata", s => Pln(s.Installment));
        Row("Dochód uwzględniony", s => Pln(s.Income));
        Row("Zobowiązania (z nową ratą)", s => Pln(s.Liabilities));
        Row("DTI (limit)", s => $"{Colored(s.WithinPolicy, Percent(s.Dti))} (limit {Percent(s.DtiLimit)})");
        Row("W polityce", s => s.WithinPolicy ? "[green]tak[/]" : "[red]nie[/]");
        Row("Maks. rata w limicie DTI", s => Pln(s.MaxInstallment));
        Row("Maks. kwota w limicie DTI", s => Pln(s.MaxAmount));
        return table;
    }

    public static void Error(IAnsiConsole console, string title, IEnumerable<string> errors)
    {
        console.MarkupLine($"[red bold]{Markup.Escape(title)}[/]");
        foreach (var error in errors) console.MarkupLine($"  [red]-[/] {Markup.Escape(error)}");
    }

    private static string Colored(bool withinPolicy, string text) => $"[{(withinPolicy ? "green" : "red")}]{text}[/]";

    private static void List(IAnsiConsole console, string title, IReadOnlyList<string> items, string color)
    {
        if (items.Count == 0) return;
        console.MarkupLine($"[bold]{Markup.Escape(title)}[/]");
        foreach (var item in items) console.MarkupLine($"  [{color}]•[/] {Markup.Escape(item)}");
    }
}

/// <summary>Podgląd pracy agenta na żywo: kolejne wywołania narzędzi, odmowy hooków i zakończenia person (z dziennika audytu).</summary>
internal sealed class LivePreview : IDisposable
{
    private readonly IAnsiConsole _console;
    private readonly object _lock;
    private readonly Audit _audit;

    public LivePreview(IAnsiConsole console, object outputLock, Audit audit)
    {
        _console = console;
        _lock = outputLock;
        _audit = audit;
        _audit.Written += Print;
    }

    private void Print(AuditEntry entry)
    {
        var line = Describe(entry);
        if (line is null) return;
        lock (_lock) _console.MarkupLine(line);
    }

    internal static string? Describe(AuditEntry entry)
    {
        var who = Markup.Escape(entry.Persona ?? "koordynator");
        return entry.Kind switch
        {
            AuditEntryKind.Hook when entry.Decision == "deny" =>
                $"[red]  x {who}: {Markup.Escape(entry.Tool ?? "")} — odmowa hooka: {Markup.Escape(entry.Reason ?? "")}[/]",
            AuditEntryKind.Hook => $"[grey]  > {who}: {Markup.Escape(entry.Tool ?? "")}[/]",
            AuditEntryKind.Persona => $"[grey]  < persona {who} zakończyła pracę[/]",
            _ => null,
        };
    }

    public void Dispose() => _audit.Written -= Print;
}
