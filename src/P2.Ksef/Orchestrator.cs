using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using AzureClub.Shared;
using Microsoft.Extensions.AI;

namespace P2.Ksef;

public sealed record SessionUsage(
    [property: JsonPropertyName("tokenyWejsciowe")] long InputTokens,
    [property: JsonPropertyName("tokenyWyjsciowe")] long OutputTokens,
    [property: JsonPropertyName("koszt")] double Cost,
    double AiCredits);

/// <summary>Sesja agenta dla jednej faktury: tura typowana, dziennik zdarzeń, stan budżetu i zużycie.</summary>
public interface IAgentSession : ITurnSession, IAsyncDisposable
{
    string Id { get; }

    SessionEventLog? EventLog { get; }

    /// <summary>Runtime zgłosił wyczerpanie budżetu kosztu sesji (execution.limits).</summary>
    bool BudgetExceeded { get; }

    SessionUsage Usage { get; }
}

public interface ISessionFactory
{
    Task<IAgentSession> CreateAsync(Invoice invoice, IReadOnlyList<AIFunction> tools, CancellationToken ct);
}

/// <summary>Liczniki sesji z perspektywy aplikacji: kryterium „liczba sesji = liczba faktur agenta, brak otwartych po przebiegu”.</summary>
public sealed class SessionCounters
{
    private long _created;
    private long _closed;
    private long _aborted;

    public long Created => Interlocked.Read(ref _created);

    public long Closed => Interlocked.Read(ref _closed);

    public long Aborted => Interlocked.Read(ref _aborted);

    public long Open => Created - Closed;

    internal void MarkCreated()
    {
        Interlocked.Increment(ref _created);
        KsefMetrics.SessionsCreated.Add(1);
        KsefMetrics.SessionsOpen.Add(1);
    }

    internal void MarkClosed()
    {
        Interlocked.Increment(ref _closed);
        KsefMetrics.SessionsOpen.Add(-1);
    }

    internal void MarkAborted()
    {
        Interlocked.Increment(ref _aborted);
        KsefMetrics.SessionsAborted.Add(1);
    }
}

public sealed record OrchestratorOptions
{
    public int Parallelism { get; init; } = 6;

    public TimeSpan TurnTimeout { get; init; } = TimeSpan.FromSeconds(60);

    public decimal ConfidenceThreshold { get; init; } = Routing.ConfidenceThreshold;

    public Slowdowns? Slowdowns { get; init; }

    /// <summary>Szablon zadania z <c>{faktura}</c> (treść z prompts/dekretacja-zadanie.md).</summary>
    public required string TaskTemplate { get; init; }
}

public sealed record KsefInvoiceResult(
    Invoice Invoice,
    InvoiceRoute Route,
    InvoiceOutcome Outcome,
    Posting? Posting,
    IReadOnlyList<string> Reasons,
    TimeSpan Duration,
    int Corrections = 0,
    TurnStatus? TurnStatus = null,
    string? SessionId = null,
    SessionUsage? Usage = null);

public enum InvoiceStage
{
    InProgress,
    Done,
}

public sealed record InvoiceProgress(Invoice Invoice, InvoiceStage Stage, KsefInvoiceResult? Result);

/// <summary>
/// Przebieg całej skrzynki: reguły w kodzie, agent tylko tam, gdzie reguła nie wystarcza (krótka sesja na fakturę,
/// <see cref="Parallel.ForEachAsync{TSource}(IEnumerable{TSource}, ParallelOptions, Func{TSource, CancellationToken, ValueTask})"/>),
/// każda faktura w osobnym spanie <c>faktura</c>.
/// </summary>
public sealed class Orchestrator(KsefReferenceData data, ISessionFactory factory, OrchestratorOptions options)
{
    private readonly Validator _validator = new(data);

    public SessionCounters Sessions { get; } = new();

    public event Action<InvoiceProgress>? Progress;

    public async Task<IReadOnlyList<KsefInvoiceResult>> ProcessAsync(IReadOnlyList<Invoice> invoices, CancellationToken ct)
    {
        var results = new KsefInvoiceResult?[invoices.Count];
        var parallelOptions = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, options.Parallelism), CancellationToken = ct };

        await Parallel.ForEachAsync(Enumerable.Range(0, invoices.Count), parallelOptions, async (index, token) =>
            results[index] = await ProcessInvoiceAsync(invoices[index], token));

        return [.. results.Select(w => w!)];
    }

    private async Task<KsefInvoiceResult> ProcessInvoiceAsync(Invoice invoice, CancellationToken ct)
    {
        using var span = Telemetry.Source.StartActivity("faktura");
        span?.SetTag("numer", invoice.Number);
        span?.SetTag("sprzedawca", invoice.Seller.Name);
        Progress?.Invoke(new InvoiceProgress(invoice, InvoiceStage.InProgress, null));

        var stopwatch = Stopwatch.StartNew();
        var decision = SupplierRules.Decide(invoice, data.Suppliers);
        KsefInvoiceResult result;
        try
        {
            result = decision.Route switch
            {
                InvoiceRoute.Rule => FromRule(invoice, decision.Posting!, stopwatch),
                InvoiceRoute.Queue => ToQueue(invoice, InvoiceRoute.Queue, [decision.Reason ?? "kolejka księgowej"], stopwatch),
                _ => await AgentAsync(invoice, span, stopwatch, ct),
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            span?.SetStatus(ActivityStatusCode.Error, e.Message);
            result = ToQueue(invoice, decision.Route, [$"błąd przetwarzania: {e.GetType().Name}: {e.Message}"], stopwatch);
        }

        var route = RouteTag(result.Route);
        var status = result.Outcome == InvoiceOutcome.Accepted ? "zaakceptowana" : "kolejka";
        span?.SetTag("sciezka", route);
        span?.SetTag("status", status);
        if (result.Reasons.Count > 0) span?.SetTag("powody", string.Join("; ", result.Reasons));
        KsefMetrics.Invoices.Add(1, new KeyValuePair<string, object?>("sciezka", route), new KeyValuePair<string, object?>("status", status));

        Progress?.Invoke(new InvoiceProgress(invoice, InvoiceStage.Done, result));
        return result;
    }

    private KsefInvoiceResult FromRule(Invoice invoice, Posting posting, Stopwatch stopwatch)
    {
        var verdict = Routing.Resolve(posting, _validator.Check(invoice, posting), options.ConfidenceThreshold);
        return new KsefInvoiceResult(invoice, InvoiceRoute.Rule, verdict.Outcome, posting, verdict.Reasons, stopwatch.Elapsed);
    }

    private static KsefInvoiceResult ToQueue(Invoice invoice, InvoiceRoute route, IReadOnlyList<string> reasons, Stopwatch stopwatch) =>
        new(invoice, route, InvoiceOutcome.Queued, null, reasons, stopwatch.Elapsed);

    private async Task<KsefInvoiceResult> AgentAsync(Invoice invoice, Activity? span, Stopwatch stopwatch, CancellationToken ct)
    {
        using var cancelTools = new CancellationTokenSource();
        var tools = new KsefTools(data, invoice, span?.Context ?? default, options.Slowdowns, cancelTools.Token);

        var session = await factory.CreateAsync(invoice, tools.Functions, ct);
        Sessions.MarkCreated();
        try
        {
            using var turn = Telemetry.Source.StartActivity("agent.tura");
            var prompt = options.TaskTemplate.Replace("{faktura}", invoice.ToPrompt(), StringComparison.Ordinal);
            var turnResult = await new CountingSession(session, Sessions).TurnAsync<Posting>(
                prompt, Json.Options, options.TurnTimeout,
                d => _validator.ModelErrors(invoice, Normalize(invoice, d)),
                session.EventLog, ct);

            var statusTag = turnResult.Status.DisplayName();
            turn?.SetTag("status", statusTag);
            turn?.SetTag("poprawki", turnResult.Corrections);
            KsefMetrics.TurnDuration.Record(turnResult.Duration.TotalSeconds, new KeyValuePair<string, object?>("status", statusTag));
            if (turnResult.Corrections > 0) KsefMetrics.Corrections.Add(turnResult.Corrections);

            return FromTurn(invoice, turnResult, session, stopwatch);
        }
        finally
        {
            // Spowolnione narzędzie nie może przeżyć sesji: anulowanie przed zamknięciem.
            await cancelTools.CancelAsync();
            try
            {
                await session.DisposeAsync();
            }
            finally
            {
                Sessions.MarkClosed();
            }
        }
    }

    private KsefInvoiceResult FromTurn(Invoice invoice, TurnResult<Posting> turn, IAgentSession session, Stopwatch stopwatch)
    {
        var posting = turn.Value is null ? null : Normalize(invoice, turn.Value);
        var reasons = new List<string>();

        if (session.BudgetExceeded) reasons.Add("przekroczony budżet kosztu sesji (execution.limits)");

        switch (turn.Status)
        {
            case TurnStatus.Ok when posting is not null:
                var verdict = Routing.Resolve(posting, _validator.Check(invoice, posting), options.ConfidenceThreshold);
                reasons.AddRange(verdict.Reasons);
                break;
            case TurnStatus.Timeout:
                reasons.Add($"przekroczony czas tury ({options.TurnTimeout.TotalSeconds:0} s); tura przerwana (AbortAsync)");
                break;
            case TurnStatus.ValidationError:
                reasons.AddRange(posting is null ? [] : _validator.DataErrors(invoice));
                reasons.AddRange(turn.Errors.Select(b => "po poprawce: " + b));
                break;
            case TurnStatus.FormatError:
                reasons.Add("niepoprawny format odpowiedzi modelu: " + string.Join("; ", turn.Errors));
                break;
            case TurnStatus.ToolError:
                reasons.Add("błąd narzędzia: " + string.Join("; ", turn.Errors));
                break;
            default:
                reasons.Add("błąd sesji: " + string.Join("; ", turn.Errors));
                break;
        }

        var accepted = reasons.Count == 0 && turn.Status == TurnStatus.Ok;
        return new KsefInvoiceResult(invoice, InvoiceRoute.Agent,
            accepted ? InvoiceOutcome.Accepted : InvoiceOutcome.Queued,
            posting, reasons, stopwatch.Elapsed, turn.Corrections, turn.Status, session.Id, session.Usage);
    }

    /// <summary>Numer faktury ustalamy w kodzie, nie na podstawie odpowiedzi modelu.</summary>
    private static Posting Normalize(Invoice invoice, Posting posting) =>
        posting with
        {
            InvoiceNumber = invoice.Number,
            Lines = posting.Lines ?? [],
            QuestionsForAccountant = posting.QuestionsForAccountant ?? [],
        };

    // Wartości tagów i metryk telemetrii zostają takie jak dotychczas (polskie nazwy ścieżek i statusów tury).
    private static string RouteTag(InvoiceRoute route) => route switch
    {
        InvoiceRoute.Rule => "regula",
        InvoiceRoute.Agent => "agent",
        InvoiceRoute.Queue => "kolejka",
        _ => route.ToString().ToLowerInvariant(),
    };

    private sealed class CountingSession(ITurnSession inner, SessionCounters counters) : ITurnSession
    {
        public Task<T?> SendAsync<T>(string prompt, JsonSerializerOptions json, TimeSpan timeout, CancellationToken ct) =>
            inner.SendAsync<T>(prompt, json, timeout, ct);

        public Task AbortAsync()
        {
            counters.MarkAborted();
            return inner.AbortAsync();
        }
    }
}
