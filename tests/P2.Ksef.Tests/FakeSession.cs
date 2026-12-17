using System.Text.Json;
using AzureClub.Shared;
using Microsoft.Extensions.AI;

namespace P2.Ksef.Tests;

/// <summary>Sesja bez modelu: odpowiedź i błędy zadaje test; zlicza wywołania i przerwania.</summary>
internal sealed class FakeSession(FakeSessionFactory factory, Invoice invoice, IReadOnlyList<AIFunction> tools) : IAgentSession
{
    public string Id { get; } = Guid.NewGuid().ToString("N");

    public SessionEventLog? EventLog => null;

    public bool BudgetExceeded => factory.BudgetExceeded;

    public SessionUsage Usage => new(100, 20, 0.5, 0.02);

    public int Turns { get; private set; }

    public bool Aborted { get; private set; }

    public bool Closed { get; private set; }

    public async Task<T?> SendAsync<T>(string prompt, JsonSerializerOptions json, TimeSpan timeout, CancellationToken ct)
    {
        Turns++;
        factory.EnterTurn();
        try
        {
            if (factory.TurnDelay is { } delay) await Task.Delay(delay, ct);
            if (factory.CallTools) await CallToolsAsync();
            var answer = factory.Answer(invoice, Turns, prompt);
            return (T?)(object?)answer;
        }
        finally
        {
            factory.ExitTurn();
        }
    }

    private async Task CallToolsAsync()
    {
        var nip = invoice.Seller.Nip;
        await Tool("plan_kont").InvokeAsync(new AIFunctionArguments { ["fraza"] = "licencje" });
        await Tool("mpk").InvokeAsync(new AIFunctionArguments { ["fraza"] = "IT" });
        await Tool("dostawca").InvokeAsync(new AIFunctionArguments { ["nip"] = nip });
        await Tool("historia_dostawcy").InvokeAsync(new AIFunctionArguments { ["nip"] = nip, ["fraza"] = null });
    }

    private AIFunction Tool(string name) => tools.Single(n => n.Name == name);

    public Task AbortAsync()
    {
        Aborted = true;
        factory.Aborts++;
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        Closed = true;
        Interlocked.Increment(ref factory.Closed);
        return ValueTask.CompletedTask;
    }
}

internal sealed class FakeSessionFactory : ISessionFactory
{
    private int _inTurn;
    private int _maxInTurn;
    public int Created;
    public int Closed;
    public int Aborts;

    public List<FakeSession> Sessions { get; } = [];

    public bool BudgetExceeded { get; set; }

    public bool CallTools { get; set; }

    public TimeSpan? TurnDelay { get; set; }

    public int MaxParallel => _maxInTurn;

    /// <summary>(faktura, numer próby od 1, prompt) → odpowiedź; wyjątek z delegata symuluje błąd runtime.</summary>
    public Func<Invoice, int, string, Posting?> Answer { get; set; } = (invoice, _, _) => Reasonable(invoice);

    public Task<IAgentSession> CreateAsync(Invoice invoice, IReadOnlyList<AIFunction> tools, CancellationToken ct)
    {
        Interlocked.Increment(ref Created);
        var session = new FakeSession(this, invoice, tools);
        lock (Sessions) Sessions.Add(session);
        return Task.FromResult<IAgentSession>(session);
    }

    public void EnterTurn()
    {
        var now = Interlocked.Increment(ref _inTurn);
        int max;
        while (now > (max = Volatile.Read(ref _maxInTurn)))
            Interlocked.CompareExchange(ref _maxInTurn, now, max);
    }

    public void ExitTurn() => Interlocked.Decrement(ref _inTurn);

    /// <summary>Poprawna dekretacja z pewnością 0,95: sprzęt powyżej progu na 010-04, usługi na 402-01, reszta na 401-02.</summary>
    public static Posting Reasonable(Invoice invoice) =>
        new(invoice.Number,
            [.. invoice.Lines.Select(w => new PostingLine(
                w.Number,
                w.Unit != "usł." && w.UnitNetPrice > 10000m ? "010-04" : w.Unit == "usł." ? "402-01" : "401-02",
                "IT", "test", w.NetValue, "uzasadnienie", ["opis"]))],
            0.95m, []);
}
