using AzureClub.Shared;

namespace P2.Ksef.Tests;

// Ta sama kolekcja co TelemetryTests: źródło ActivitySource i Meter są globalne dla procesu.
[Collection("Telemetry")]
public class OrchestratorTests
{
    private static readonly KsefReferenceData Data = TestData.Ksef;

    private static Orchestrator Create(FakeSessionFactory factory, int parallelism = 6, TimeSpan? turnTimeout = null, Slowdowns? slowdowns = null) =>
        new(Data, factory, TestData.Options(parallelism, turnTimeout, slowdowns));

    private static IReadOnlyList<Invoice> Invoices(params string[] numbers) =>
        [.. Data.LoadInbox().Where(f => numbers.Length == 0 || numbers.Contains(f.Number))];

    [Fact]
    public async Task Rule_handled_invoices_create_no_sessions_and_sessions_match_agent_invoices()
    {
        var factory = new FakeSessionFactory();
        var orchestrator = Create(factory);

        var results = await orchestrator.ProcessAsync(Invoices(), CancellationToken.None);

        results.Count.ShouldBe(40);
        results.Count(w => w.Route == InvoiceRoute.Rule).ShouldBe(27);
        results.Count(w => w.Route == InvoiceRoute.Agent).ShouldBe(12);
        results.Count(w => w.Route == InvoiceRoute.Queue).ShouldBe(1);
        factory.Created.ShouldBe(12);
        orchestrator.Sessions.Created.ShouldBe(12);
        orchestrator.Sessions.Closed.ShouldBe(12);
        orchestrator.Sessions.Open.ShouldBe(0);
        factory.Closed.ShouldBe(12);
        factory.Sessions.ShouldAllBe(s => s.Closed);

        results.Where(w => w.Route == InvoiceRoute.Rule).ShouldAllBe(w => w.Outcome == InvoiceOutcome.Accepted);
        results.Count(w => w.Route == InvoiceRoute.Agent && w.Outcome == InvoiceOutcome.Accepted).ShouldBe(11);
        results.Single(w => w.Invoice.Number == "FA/2026/11/0157").Reasons.ShouldContain(p => p.Contains("EUR"));
    }

    [Fact]
    public async Task Results_are_in_invoice_order_regardless_of_parallelism()
    {
        var factory = new FakeSessionFactory { TurnDelay = TimeSpan.FromMilliseconds(20) };
        var invoices = Invoices();

        var results = await Create(factory).ProcessAsync(invoices, CancellationToken.None);

        results.Select(w => w.Invoice.Number).ShouldBe(invoices.Select(f => f.Number));
    }

    [Fact]
    public async Task Validation_error_gets_one_correction_in_the_same_session()
    {
        var factory = new FakeSessionFactory
        {
            Answer = (invoice, attempt, _) => attempt == 1
                ? TestData.Posting(invoice, "402-09", "IT")
                : TestData.Posting(invoice, "402-01", "IT"),
        };

        var result = (await Create(factory).ProcessAsync(Invoices("FA/2026/11/0152"), CancellationToken.None)).Single();

        result.Outcome.ShouldBe(InvoiceOutcome.Accepted);
        result.Corrections.ShouldBe(1);
        result.Posting!.Lines.ShouldAllBe(p => p.Account == "402-01");
        factory.Sessions.Single().Turns.ShouldBe(2);
        factory.Created.ShouldBe(1);
    }

    [Fact]
    public async Task Correction_that_does_not_help_sends_invoice_to_queue_with_reasons()
    {
        var factory = new FakeSessionFactory { Answer = (invoice, _, _) => TestData.Posting(invoice, "402-09", "IT", 1m) };

        var result = (await Create(factory).ProcessAsync(Invoices("FA/2026/11/0152"), CancellationToken.None)).Single();

        result.Outcome.ShouldBe(InvoiceOutcome.Queued);
        result.TurnStatus.ShouldBe(TurnStatus.ValidationError);
        result.Reasons.ShouldContain(p => p.Contains("nieaktywne"));
        factory.Sessions.Single().Turns.ShouldBe(2);
    }

    [Fact]
    public async Task Sum_mismatch_goes_to_queue_without_corrections()
    {
        var factory = new FakeSessionFactory { Answer = (invoice, _, _) => TestData.Posting(invoice, "401-02", "ADMIN") };

        var result = (await Create(factory).ProcessAsync(Invoices("FA/2026/11/0163"), CancellationToken.None)).Single();

        result.Outcome.ShouldBe(InvoiceOutcome.Queued);
        result.Corrections.ShouldBe(0);
        result.Reasons.ShouldContain(p => p.Contains("niezgodność sum na fakturze"));
        factory.Sessions.Single().Turns.ShouldBe(1);
    }

    [Fact]
    public async Task Low_confidence_and_questions_for_accountant_go_to_queue()
    {
        var factory = new FakeSessionFactory
        {
            Answer = (invoice, _, _) => TestData.Posting(invoice, "409-02", "ADMIN", 0.4m) with { QuestionsForAccountant = ["Czego dotyczy umowa 12/2026?"] },
        };

        var result = (await Create(factory).ProcessAsync(Invoices("FA/2026/11/0171"), CancellationToken.None)).Single();

        result.Outcome.ShouldBe(InvoiceOutcome.Queued);
        result.Reasons.ShouldContain(p => p.Contains("pewność 0.40"));
        result.Reasons.ShouldContain(p => p.Contains("umowa 12/2026"));
    }

    [Fact]
    public async Task Turn_timeout_ends_with_AbortAsync_invoice_goes_to_queue_without_open_sessions()
    {
        var factory = new FakeSessionFactory { Answer = (_, _, _) => throw new TimeoutException("limit czasu") };
        var orchestrator = Create(factory, turnTimeout: TimeSpan.FromSeconds(1));

        var result = (await orchestrator.ProcessAsync(Invoices("FA/2026/11/0160"), CancellationToken.None)).Single();

        result.Outcome.ShouldBe(InvoiceOutcome.Queued);
        result.TurnStatus.ShouldBe(TurnStatus.Timeout);
        result.Reasons.ShouldContain(p => p.Contains("przekroczony czas"));
        factory.Aborts.ShouldBe(1);
        orchestrator.Sessions.Aborted.ShouldBe(1);
        orchestrator.Sessions.Open.ShouldBe(0);
        factory.Sessions.Single().Closed.ShouldBeTrue();
    }

    [Fact]
    public async Task Failure_of_one_session_does_not_stop_other_invoices()
    {
        var factory = new FakeSessionFactory
        {
            Answer = (invoice, _, _) => invoice.Number.EndsWith("0147", StringComparison.Ordinal)
                ? throw new IOException("zerwane połączenie z runtime")
                : FakeSessionFactory.Reasonable(invoice),
        };
        var orchestrator = Create(factory);

        var results = await orchestrator.ProcessAsync(Invoices(), CancellationToken.None);

        var failure = results.Single(w => w.Invoice.Number == "FA/2026/11/0147");
        failure.Outcome.ShouldBe(InvoiceOutcome.Queued);
        failure.Reasons.ShouldContain(p => p.Contains("zerwane połączenie"));
        results.Count(w => w.Outcome == InvoiceOutcome.Accepted).ShouldBe(27 + 10);
        orchestrator.Sessions.Open.ShouldBe(0);
    }

    [Fact]
    public async Task Exceeded_cost_budget_sends_invoice_to_queue()
    {
        var factory = new FakeSessionFactory { BudgetExceeded = true };

        var result = (await Create(factory).ProcessAsync(Invoices("FA/2026/11/0155"), CancellationToken.None)).Single();

        result.Outcome.ShouldBe(InvoiceOutcome.Queued);
        result.Reasons.ShouldContain(p => p.Contains("budżet"));
    }

    [Fact]
    public async Task Parallelism_does_not_exceed_configured_limit()
    {
        var factory = new FakeSessionFactory { TurnDelay = TimeSpan.FromMilliseconds(60) };

        await Create(factory, parallelism: 3).ProcessAsync(Invoices(), CancellationToken.None);

        factory.MaxParallel.ShouldBeInRange(2, 3);
    }

    [Fact]
    public async Task Prompt_contains_invoice_and_posting_task()
    {
        string? prompt = null;
        var factory = new FakeSessionFactory { Answer = (invoice, _, p) => { prompt = p; return FakeSessionFactory.Reasonable(invoice); } };

        await Create(factory).ProcessAsync(Invoices("FA/2026/11/0147"), CancellationToken.None);

        prompt.ShouldNotBeNull().ShouldContain("Faktura FA/2026/11/0147");
        prompt.ShouldContain("Laptop 14\" (i7, 32 GB) dla zespołu IT");
        prompt.ShouldContain("Zadanie: zaproponować dekretację każdej pozycji według skilla dekretacja.");
    }

    [Fact]
    public async Task Progress_reports_start_and_end_of_each_invoice()
    {
        var factory = new FakeSessionFactory();
        var orchestrator = Create(factory);
        var events = new System.Collections.Concurrent.ConcurrentBag<InvoiceProgress>();
        orchestrator.Progress += events.Add;

        await orchestrator.ProcessAsync(Invoices(), CancellationToken.None);

        events.Count(z => z.Stage == InvoiceStage.InProgress).ShouldBe(40);
        events.Count(z => z.Stage == InvoiceStage.Done).ShouldBe(40);
        events.Where(z => z.Stage == InvoiceStage.Done).ShouldAllBe(z => z.Result != null);
    }
}
