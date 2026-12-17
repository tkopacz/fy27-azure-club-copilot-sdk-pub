using Spectre.Console;

namespace AzureClub.P4.Factory.Tests;

public sealed class LiveViewTests
{
    private sealed record Fixture(LiveView View, IAnsiConsole Terminal, StringWriter Output, StringWriter LineOutput, List<Worker> Workers);

    private static Fixture Create()
    {
        var output = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Interactive = InteractionSupport.No,
            Out = new AnsiConsoleOutput(output),
        });
        console.Profile.Width = 200;
        var lineOutput = new StringWriter();
        var workers = new List<Worker>();
        return new Fixture(new LiveView(console, lineOutput, interactive: false, () => workers), console, output, lineOutput, workers);
    }

    private static string Render(Fixture s)
    {
        s.Terminal.Write(s.View.Render());
        return s.Output.ToString();
    }

    [Fact]
    public void Table_shows_gate_state_and_recent_worker_events()
    {
        var s = Create();
        var directory = new Worker("a1b2", "catalog", "zadanie", "kontener");
        directory.SetState(WorkerState.Working, "narzędzie apply_patch: services/catalog/Program.cs");
        directory.RecordTests(new GateResult(true, "3 zaliczone"));
        var cart = new Worker("c3d4", "cart", "zadanie", "kontener");
        cart.SetState(WorkerState.Suspended, "brak zdarzeń przez 5 min — przerwanie sesji (AbortAsync)");
        s.Workers.AddRange([directory, cart]);
        s.View.Log("start_worker(catalog)");

        var text = Render(s);

        text.ShouldContain("a1b2");
        text.ShouldContain("catalog");
        text.ShouldContain("Pracuje");
        text.ShouldContain("Zawieszony");
        text.ShouldContain("Ostatnie zdarzenia");
        text.ShouldContain("narzędzie apply_patch: services/catalog/Program.cs");
        text.ShouldContain("koordynator");
        text.ShouldContain("start_worker(catalog)");
    }

    [Fact]
    public void Markup_characters_in_events_do_not_break_view()
    {
        var s = Create();
        var worker = new Worker("e5f6", "payments", "zadanie", "kontener");
        worker.Report("narzędzie bash: dotnet test [Release] [/] [oops");
        s.Workers.Add(worker);

        Render(s).ShouldContain("dotnet test [Release] [/] [oops");
    }

    [Fact]
    public async Task With_redirected_output_view_writes_lines_without_ansi_sequences()
    {
        var s = Create();
        var worker = new Worker("a1b2", "catalog", "zadanie", "kontener");
        s.Workers.Add(worker);

        var result = await s.View.RunAsync(async () =>
        {
            worker.Report("sonda sieci (host): example.com zablokowane");
            s.View.Log("run_gate(testy)");
            await Task.Delay(150);
            worker.Report("praca zakończona");
            return 42;
        }, TimeSpan.FromMilliseconds(20));

        result.ShouldBe(42);
        var lines = s.LineOutput.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        lines.ShouldContain(l => l.Contains("[catalog/a1b2] sonda sieci (host): example.com zablokowane"));
        lines.ShouldContain(l => l.Contains("[koordynator] run_gate(testy)"));
        lines.ShouldContain(l => l.Contains("[catalog/a1b2] praca zakończona"));
        s.LineOutput.ToString().ShouldNotContain("\u001b[");
    }

    [Fact]
    public void Each_event_is_printed_once_in_line_mode()
    {
        var s = Create();
        var worker = new Worker("a1b2", "catalog", "zadanie", "kontener");
        s.Workers.Add(worker);
        worker.Report("pierwsze");

        s.View.NewLines().Count.ShouldBe(1);
        s.View.NewLines().ShouldBeEmpty();

        worker.Report("drugie");
        s.View.Log("trzecie");
        var newLines = s.View.NewLines();
        newLines.Count.ShouldBe(2);
        newLines.ShouldContain(l => l.Contains("drugie"));
        newLines.ShouldContain(l => l.Contains("trzecie"));
    }

    [Fact]
    public void Summary_shows_service_state_tests_verdict_and_patch()
    {
        var s = Create();
        var ready = new Worker("a1b2", "catalog", "zadanie", "kontener") { PatchFile = "out/catalog.patch" };
        ready.SetState(WorkerState.Closed);
        ready.RecordTests(new GateResult(true, "Zaliczone: 4"));
        ready.RecordReview(new GateResult(true, "werdykt: ok", new ReviewVerdict(ReviewVerdict.Ok, [])));
        var broken = new Worker("c3d4", "cart", "zadanie", "kontener") { Error = "kontener nie wystartował" };
        broken.SetState(WorkerState.Failed);
        var cloud = new Worker("e5f6", "orders", "zadanie", "chmura")
        {
            PrUrl = "https://github.com/contoso/contoso-sklep/pull/7",
            LinkMissionControl = "https://github.com/copilot/tasks/abc",
        };
        s.Workers.AddRange([ready, broken, cloud]);

        var lines = s.View.SummaryLines();

        lines.ShouldContain(l => l.Contains("catalog") && l.Contains("Zamkniety") && l.Contains("testy: ok") && l.Contains("recenzja: ok") && l.Contains("out/catalog.patch"));
        lines.ShouldContain(l => l.Contains("cart") && l.Contains("Blad") && l.Contains("kontener nie wystartował"));
        lines.ShouldContain(l => l.Contains("orders") && l.Contains("pull/7") && l.Contains("copilot/tasks/abc"));
    }

    [Fact]
    public void Reviewer_comments_go_to_summary()
    {
        var s = Create();
        var worker = new Worker("a1b2", "catalog", "zadanie", "kontener");
        worker.RecordReview(new GateResult(false, "uwagi", new ReviewVerdict(ReviewVerdict.WithComments, ["brak testu nagłówka HSTS"])));
        s.Workers.Add(worker);

        s.View.SummaryLines().ShouldContain(l => l.Contains("brak testu nagłówka HSTS"));
    }
}
