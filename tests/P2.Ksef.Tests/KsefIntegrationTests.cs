using System.Diagnostics;
using System.Text;
using System.Text.Json;
using AzureClub.Shared;
using Microsoft.Copilot;
using Xunit.Abstractions;

namespace P2.Ksef.Tests;

/// <summary>
/// Testy z prawdziwym modelem (konto zalogowane w GitHub CLI): <c>dotnet test --filter Category=Integracja</c>.
/// Sprawdzają kryteria akceptacji 1, 2, 4 i 5 z examples.md (4.10); kryterium 3 i 6 pokrywają testy jednostkowe.
/// </summary>
[Trait("Category", "Integracja")]
[Collection("Telemetry")]
public class KsefIntegrationTests(ITestOutputHelper output)
{
    private static readonly KsefReferenceData Data = TestData.Ksef;

    private static string PromptDirectory => Path.Combine(Repo.Root, "src", "P2.Ksef", "prompts");

    private static string NewOutputDirectory() => Repo.Out("testy-ksef", Guid.NewGuid().ToString("N")[..8]);

    private static CopilotFactory NewFactory() => new(new AppOptions { Limits = { LargeOutputBytes = 2000 } });

    private static Microsoft.Copilot.SystemMessageConfig Prompt() =>
        SystemPrompt.Customize(Prompts.Load("dekretacja-system", PromptDirectory), Prompts.Load("dekretacja-zasady", PromptDirectory));

    private static Orchestrator NewOrchestrator(CopilotFactory copilot, string outputDirectory, OrchestratorOptions options) =>
        new(Data, new CopilotSessionFactory(copilot, Prompt(), Path.Combine(outputDirectory, "zdarzenia")), options);

    private static IReadOnlyList<Invoice> Invoices(params string[] numbers) =>
        [.. Data.LoadInbox().Where(f => numbers.Length == 0 || numbers.Contains(f.Number))];

    [Fact]
    public async Task Criterion_2_invoice_0147_gets_010_04_402_03_402_05_and_MPK_IT()
    {
        await using var copilot = NewFactory();
        var orchestrator = NewOrchestrator(copilot, NewOutputDirectory(), TestData.Options());

        var results = await orchestrator.ProcessAsync(Invoices("FA/2026/11/0147"), CancellationToken.None);

        var result = results.Single();
        output.WriteLine($"{result.Invoice.Number}: {result.Outcome}, pewność {result.Posting?.Confidence}, poprawki {result.Corrections}, status {result.TurnStatus}, powody: {string.Join("; ", result.Reasons)}");
        result.Posting.ShouldNotBeNull(string.Join("; ", result.Reasons));
        var lines = result.Posting.Lines.OrderBy(p => p.LineNumber).ToList();
        lines.Select(p => p.Account).ShouldBe(["010-04", "402-03", "402-05"]);
        lines.ShouldAllBe(p => p.Mpk == "IT");
        result.Corrections.ShouldBeLessThanOrEqualTo(1);
        orchestrator.Sessions.Created.ShouldBe(1);
        orchestrator.Sessions.Open.ShouldBe(0);
    }

    [Fact]
    public async Task Criterion_4_Northwind_Logistyka_supplier_history_result_fits_in_LargeOutput()
    {
        await using var copilot = NewFactory();
        var directory = NewOutputDirectory();
        var orchestrator = NewOrchestrator(copilot, directory, TestData.Options());
        var invoice = Invoices("FA/2026/11/0160").Single();
        var fullHistory = Data.History.For(invoice.Seller.Nip);

        await orchestrator.ProcessAsync([invoice], CancellationToken.None);

        var log = JsonlEventLog.Load(Path.Combine(directory, "zdarzenia"));
        var history = log.Results("historia_dostawcy");
        history.ShouldNotBeEmpty("model nie wywołał historia_dostawcy");
        foreach (var w in history)
        {
            output.WriteLine($"historia_dostawcy: w kontekście modelu {w.ContextBytes} B (limit LargeOutput {w.ThresholdBytes:0} B), " +
                              $"~{w.Tokens:0} tokenów; oryginał ~{w.OriginalTokens?.ToString("0") ?? "n/d"} tokenów; wpisów historii dostawcy: {fullHistory.Count}");
            w.ContextBytes.ShouldBeLessThanOrEqualTo(2000);
            w.OriginalTokens.ShouldNotBeNull("wynik miał być zapisany do pliku (LargeOutput), nie wstawiony do kontekstu");
            w.OriginalTokens!.Value.ShouldBeGreaterThan(w.Tokens * 10);
        }
    }

    [Fact]
    public async Task Criterion_5_turn_timeout_with_slowed_tool_ends_with_AbortAsync_and_invoice_goes_to_queue()
    {
        await using var copilot = NewFactory();
        var orchestrator = NewOrchestrator(copilot, NewOutputDirectory(),
            TestData.Options(turnTimeout: TimeSpan.FromSeconds(8), slowdowns: Slowdowns.Parse("historia_dostawcy=90s")));
        var stopwatch = Stopwatch.StartNew();

        var results = await orchestrator.ProcessAsync(Invoices("FA/2026/11/0160"), CancellationToken.None);

        stopwatch.Stop();
        var result = results.Single();
        output.WriteLine($"czas {stopwatch.Elapsed.TotalSeconds:0.0} s, status {result.TurnStatus}, powody: {string.Join("; ", result.Reasons)}");
        result.TurnStatus.ShouldBe(TurnStatus.Timeout);
        result.Outcome.ShouldBe(InvoiceOutcome.Queued);
        orchestrator.Sessions.Aborted.ShouldBe(1);
        orchestrator.Sessions.Created.ShouldBe(1);
        orchestrator.Sessions.Open.ShouldBe(0);
        stopwatch.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(45), "narzędzie spowolnione o 90 s nie może przedłużyć przebiegu");
    }

    [Fact]
    public async Task SendAndWaitAsync_after_timeout_throws_and_AbortAsync_releases_session()
    {
        await using var copilot = NewFactory();
        var invoice = Invoices("FA/2026/11/0160").Single();
        using var cancellation = new CancellationTokenSource();
        var tools = new KsefTools(Data, invoice, default, Slowdowns.Parse("historia_dostawcy=90s"), cancellation.Token);
        var options = copilot.SessionOptions(tools.Functions, Prompt(), additionalAllowedTools: [CopilotSessionFactory.SkillTool]);
        options.Skills = new SessionSkillOptions { Directories = [Repo.Skills()], Enabled = true };
        var prompt = TestData.TaskTemplate.Replace("{faktura}", invoice.ToPrompt(), StringComparison.Ordinal);

        await using var session = await copilot.Client.CreateSessionAsync(options);
        var stopwatch = Stopwatch.StartNew();
        var exception = await Should.ThrowAsync<Exception>(() =>
            session.SendAndWaitAsync<Posting>(prompt, Json.Options, TimeSpan.FromSeconds(8)));
        output.WriteLine($"SendAndWaitAsync<T> po {stopwatch.Elapsed.TotalSeconds:0.0} s: {exception.GetType().FullName}: {exception.Message}");

        await session.AbortAsync();
        await cancellation.CancelAsync();
        exception.ShouldBeOfType<TimeoutException>();
    }

    [Fact]
    public async Task Criterion_1_full_run_of_40_invoices_creates_exactly_12_sessions()
    {
        await using var copilot = NewFactory();
        var directory = NewOutputDirectory();
        var orchestrator = NewOrchestrator(copilot, directory, TestData.Options(parallelism: 6));
        var stopwatch = Stopwatch.StartNew();

        var results = await orchestrator.ProcessAsync(Invoices(), CancellationToken.None);

        stopwatch.Stop();
        var summary = RunSummary.From(results, orchestrator.Sessions, stopwatch.Elapsed);
        foreach (var (name, value) in summary.Rows()) output.WriteLine($"{name}: {value}");

        results.Count.ShouldBe(40);
        results.Count(w => w.Route == InvoiceRoute.Rule).ShouldBe(27);
        results.Count(w => w.Route == InvoiceRoute.Queue).ShouldBe(1);
        results.Count(w => w.Route == InvoiceRoute.Agent).ShouldBe(12);
        orchestrator.Sessions.Created.ShouldBe(12);
        orchestrator.Sessions.Closed.ShouldBe(12);
        orchestrator.Sessions.Open.ShouldBe(0);
        Directory.GetFiles(Path.Combine(directory, "zdarzenia"), "*.jsonl").Length.ShouldBe(12);
    }

    /// <summary>Dziennik zdarzeń zapisany przez <see cref="SessionEventLog"/> (jedna sesja = jeden plik .jsonl).</summary>
    private sealed class JsonlEventLog
    {
        public sealed record ToolResult(string Tool, int ContextBytes, double ThresholdBytes, double Tokens, double? OriginalTokens);

        private readonly List<ToolResult> _results = [];

        public IReadOnlyList<ToolResult> Results(string tool) => [.. _results.Where(w => w.Tool == tool)];

        public static JsonlEventLog Load(string directory)
        {
            var log = new JsonlEventLog();
            foreach (var file in Directory.GetFiles(directory, "*.jsonl"))
            {
                var names = new Dictionary<string, string>();
                foreach (var line in File.ReadLines(file))
                {
                    using var document = JsonDocument.Parse(line);
                    var root = document.RootElement;
                    var data = root.GetProperty("data");
                    switch (root.GetProperty("type").GetString())
                    {
                        case "tool.execution_start":
                            names[data.GetProperty("toolCallId").GetString()!] = data.GetProperty("toolName").GetString()!;
                            break;
                        case "tool.execution_complete" when names.TryGetValue(data.GetProperty("toolCallId").GetString()!, out var name):
                            var content = data.GetProperty("result").GetProperty("content").GetString() ?? "";
                            var metrics = data.GetProperty("toolTelemetry").GetProperty("metrics");
                            log._results.Add(new ToolResult(
                                name,
                                Encoding.UTF8.GetByteCount(content),
                                metrics.GetProperty("large_output_threshold_bytes").GetDouble(),
                                metrics.GetProperty("result_token_count").GetDouble(),
                                metrics.TryGetProperty("large_output_original_token_estimate", out var original) ? original.GetDouble() : null));
                            break;
                    }
                }
            }

            return log;
        }
    }
}
