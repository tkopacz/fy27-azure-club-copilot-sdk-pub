using Spectre.Console;
using Spectre.Console.Rendering;

namespace AzureClub.P4.Factory;

/// <summary>
/// Widok na żywo: tabela stanów workerów i panel ostatnich zdarzeń (Spectre.Console). Gdy wyjście jest przekierowane,
/// zamiast animowanego widoku powstaje czytelny log liniowy (jedna linia na zdarzenie, bez sekwencji ANSI).
/// </summary>
public sealed class LiveView(IAnsiConsole console, TextWriter lineOutput, bool interactive, Func<IReadOnlyList<Worker>> workers)
{
    private const int MaxPanelEntries = 10;
    private const int MaxEventLength = 120;
    private const int MaxCoordinatorEntries = 200;

    private readonly object _lock = new();
    private readonly List<CoordinatorEntry> _coordinator = [];
    private readonly Dictionary<string, DateTimeOffset> _printedEvents = [];
    private long _coordinatorNumber;
    private long _printedCoordinatorNumber;

    public static bool IsOutputRedirected => Console.IsOutputRedirected;

    /// <summary>Wpis koordynatora (np. wywołanie narzędzia): trafia do panelu zdarzeń albo do logu liniowego.</summary>
    public void Log(string text)
    {
        lock (_lock)
        {
            _coordinator.Add(new CoordinatorEntry(++_coordinatorNumber, DateTimeOffset.UtcNow, SingleLine(text)));
            if (_coordinator.Count > MaxCoordinatorEntries)
                _coordinator.RemoveAt(0);
        }
    }

    /// <summary>Wykonuje <paramref name="work"/>, a w tym czasie odświeża widok (albo dopisuje linie logu).</summary>
    public async Task<T> RunAsync<T>(Func<Task<T>> work, TimeSpan? delay = null)
    {
        var period = delay ?? TimeSpan.FromMilliseconds(interactive ? 250 : 500);
        if (!interactive)
        {
            var running = work();
            while (!running.IsCompleted)
            {
                Print();
                await Task.WhenAny(running, Task.Delay(period));
            }
            Print();
            return await running;
        }

        return await console.Live(Render())
            .AutoClear(false)
            .Overflow(VerticalOverflow.Ellipsis)
            .Cropping(VerticalOverflowCropping.Top)
            .StartAsync(async context =>
            {
                var running = work();
                while (!running.IsCompleted)
                {
                    context.UpdateTarget(Render());
                    await Task.WhenAny(running, Task.Delay(period));
                }
                context.UpdateTarget(Render());
                return await running;
            });
    }

    public IRenderable Render()
    {
        var table = new Table().Border(TableBorder.Rounded).Expand().Title("[bold]Fabryka poprawek[/]");
        foreach (var column in new[] { "Usługa (worker)", "Stan", "Testy", "Recenzja", "Pliki", "Ostatnie zdarzenie" })
            table.AddColumn(column);

        var list = workers();
        if (list.Count == 0)
            table.AddRow(new Markup("[grey]koordynator planuje zadania…[/]"), new Markup(""), new Markup(""), new Markup(""), new Markup(""), new Markup(""));
        foreach (var worker in list)
        {
            table.AddRow(
                new Markup($"{Markup.Escape(worker.Service)} [grey]({Markup.Escape(worker.Id)})[/]"),
                new Markup($"[{StateColor(worker.State)}]{worker.State.Label()}[/]"),
                new Markup(Gate(worker.TestsOk, "ok", "nie")),
                new Markup(Gate(worker.ReviewOk, "ok", "uwagi")),
                new Markup(worker.ChangedFiles.Count.ToString()),
                new Markup(Markup.Escape(Truncate(SingleLine(worker.LastEvent ?? ""), MaxEventLength))));
        }

        var entries = PanelEntries(list).Select(w =>
            (IRenderable)new Markup($"[grey]{w.Time.ToLocalTime():HH:mm:ss}[/] [bold]{Markup.Escape(w.Source)}[/] {Markup.Escape(Truncate(w.Description, MaxEventLength))}")).ToList();
        if (entries.Count == 0)
            entries.Add(new Markup("[grey]brak zdarzeń[/]"));
        var panel = new Panel(new Rows(entries)).Header("Ostatnie zdarzenia").Expand();

        return new Rows(table, panel);
    }

    /// <summary>Tryb liniowy: nowe zdarzenia od poprzedniego wywołania, każde dokładnie raz, w kolejności czasu.</summary>
    public IReadOnlyList<string> NewLines()
    {
        var list = workers();
        var newLines = new List<(DateTimeOffset Time, string Line)>();
        lock (_lock)
        {
            foreach (var worker in list)
            {
                var printed = _printedEvents.GetValueOrDefault(worker.Id);
                foreach (var evt in worker.RecentEvents.Where(z => z.Time > printed).OrderBy(z => z.Time))
                {
                    newLines.Add((evt.Time, Line(evt.Time, $"{worker.Service}/{worker.Id}", evt.Description)));
                    _printedEvents[worker.Id] = evt.Time;
                }
            }
            foreach (var entry in _coordinator.Where(w => w.Number > _printedCoordinatorNumber))
            {
                newLines.Add((entry.Time, Line(entry.Time, "koordynator", entry.Description)));
                _printedCoordinatorNumber = entry.Number;
            }
        }
        return [.. newLines.OrderBy(w => w.Time).Select(w => w.Line)];
    }

    /// <summary>Podsumowanie po przebiegu: usługa, stan, testy, werdykt recenzenta, łatka albo PR.</summary>
    public IReadOnlyList<string> SummaryLines()
    {
        var lines = new List<string>();
        foreach (var worker in workers().OrderBy(w => w.Service, StringComparer.Ordinal))
        {
            var result = new List<string>();
            if (worker.PatchFile is not null)
                result.Add($"łatka: {worker.PatchFile}");
            if (worker.PrUrl is not null)
                result.Add($"PR: {worker.PrUrl}");
            if (worker.LinkMissionControl is not null)
                result.Add($"Mission Control: {worker.LinkMissionControl}");
            if (worker.Error is not null)
                result.Add($"błąd: {Truncate(SingleLine(worker.Error), 200)}");

            lines.Add($"{worker.Service,-11} [{worker.Id}] stan: {worker.State.Label()}; testy: {Gate(worker.TestsOk, "ok", "nie", color: false)}; " +
                $"recenzja: {Gate(worker.ReviewOk, "ok", "uwagi", color: false)}" +
                (result.Count > 0 ? "; " + string.Join("; ", result) : ""));
            foreach (var comment in worker.Verdict?.Comments ?? [])
                lines.Add($"{"",-11}   uwaga recenzenta: {Truncate(SingleLine(comment), 200)}");
        }
        return lines;
    }

    public void ShowSummary()
    {
        if (!interactive)
        {
            lineOutput.WriteLine("Podsumowanie:");
            foreach (var line in SummaryLines())
                lineOutput.WriteLine("  " + line);
            return;
        }

        var table = new Table().Border(TableBorder.Rounded).Title("[bold]Podsumowanie[/]");
        foreach (var column in new[] { "Usługa", "Stan", "Testy", "Recenzja", "Wynik" })
            table.AddColumn(column);
        foreach (var worker in workers().OrderBy(w => w.Service, StringComparer.Ordinal))
        {
            var result = worker.PatchFile ?? worker.PrUrl ?? worker.Error ?? "—";
            if (worker.LinkMissionControl is not null)
                result += $"\n{worker.LinkMissionControl}";
            table.AddRow(
                new Markup(Markup.Escape(worker.Service)),
                new Markup($"[{StateColor(worker.State)}]{worker.State.Label()}[/]"),
                new Markup(Gate(worker.TestsOk, "ok", "nie")),
                new Markup(Gate(worker.ReviewOk, "ok", "uwagi")),
                new Markup(Markup.Escape(Truncate(SingleLine(result), 160))));
        }
        console.Write(table);
        foreach (var worker in workers().OrderBy(w => w.Service, StringComparer.Ordinal))
            foreach (var comment in worker.Verdict?.Comments ?? [])
                console.MarkupLine($"[yellow]{Markup.Escape(worker.Service)}[/] — uwaga recenzenta: {Markup.Escape(Truncate(SingleLine(comment), 200))}");
    }

    private void Print()
    {
        foreach (var line in NewLines())
            lineOutput.WriteLine(line);
        lineOutput.Flush();
    }

    private IEnumerable<Entry> PanelEntries(IReadOnlyList<Worker> list)
    {
        var entries = list.SelectMany(w => w.RecentEvents.Select(z => new Entry(z.Time, $"{w.Service}/{w.Id}", z.Description))).ToList();
        lock (_lock)
            entries.AddRange(_coordinator.Select(w => new Entry(w.Time, "koordynator", w.Description)));
        return entries.OrderBy(w => w.Time).TakeLast(MaxPanelEntries);
    }

    private static string Line(DateTimeOffset time, string source, string description) =>
        $"{time.ToLocalTime():HH:mm:ss} [{source}] {SingleLine(description)}";

    private static string Gate(bool? result, string ok, string no, bool color = true) => result switch
    {
        true => color ? $"[green]{ok}[/]" : ok,
        false => color ? $"[red]{no}[/]" : no,
        null => color ? "[grey]—[/]" : "—",
    };

    private static string StateColor(WorkerState state) => state switch
    {
        WorkerState.Starting => "yellow",
        WorkerState.Working => "blue",
        WorkerState.Ready => "green",
        WorkerState.Closed => "green bold",
        _ => "red",
    };

    private static string SingleLine(string text) => text.ReplaceLineEndings(" ").Trim();

    private static string Truncate(string text, int max) => text.Length <= max ? text : text[..max] + "…";

    private sealed record CoordinatorEntry(long Number, DateTimeOffset Time, string Description);

    private sealed record Entry(DateTimeOffset Time, string Source, string Description);
}
