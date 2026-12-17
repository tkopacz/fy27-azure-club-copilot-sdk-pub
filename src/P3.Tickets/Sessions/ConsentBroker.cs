using System.Collections.Concurrent;
using System.Text.Json;

namespace AzureClub.Tickets.Sessions;

public enum ConsentDecision
{
    Granted,
    Denied,
    NoDecision,
}

public sealed record ConsentRequest(string Id, string SessionId, string ToolName, string Description, JsonElement? Arguments);

/// <summary>
/// Pośrednik między runtime (OnRequest czeka na decyzję) a przeglądarką klienta (przycisk Zgoda/Odmowa przez HTTP).
/// Brak decyzji w limicie czasu oznacza odmowę; decyzja musi trafić do tej samej sesji, której dotyczy prośba.
/// </summary>
public sealed class ConsentBroker(TimeSpan timeout)
{
    private sealed record PendingConsent(ConsentRequest Request, TaskCompletionSource<ConsentDecision> Completion);

    private readonly ConcurrentDictionary<string, PendingConsent> _pending = new();

    public Task<ConsentDecision> RequestAsync(string sessionId, string tool, string description, JsonElement? arguments,
        Action<ConsentRequest>? notify, CancellationToken ct)
    {
        var request = new ConsentRequest(Guid.NewGuid().ToString("N"), sessionId, tool, description, arguments);
        var pending = new PendingConsent(request, new TaskCompletionSource<ConsentDecision>(TaskCreationOptions.RunContinuationsAsynchronously));
        _pending[request.Id] = pending;
        notify?.Invoke(request);
        return WaitForDecisionAsync(pending, ct);
    }

    public bool Resolve(string sessionId, string requestId, bool granted)
    {
        if (!_pending.TryGetValue(requestId, out var pending) || pending.Request.SessionId != sessionId)
            return false;
        return pending.Completion.TrySetResult(granted ? ConsentDecision.Granted : ConsentDecision.Denied);
    }

    public IReadOnlyList<ConsentRequest> Pending(string sessionId) =>
        _pending.Values.Where(o => o.Request.SessionId == sessionId).Select(o => o.Request).ToList();

    /// <summary>Kończy wszystkie prośby sesji odmową (np. po usunięciu sesji).</summary>
    public void CancelSession(string sessionId)
    {
        foreach (var pending in _pending.Values.Where(o => o.Request.SessionId == sessionId))
            pending.Completion.TrySetResult(ConsentDecision.Denied);
    }

    private async Task<ConsentDecision> WaitForDecisionAsync(PendingConsent pending, CancellationToken ct)
    {
        using var timeoutSource = new CancellationTokenSource(timeout);
        using var timeoutRegistration = timeoutSource.Token.Register(() => pending.Completion.TrySetResult(ConsentDecision.NoDecision));
        using var cancellationRegistration = ct.Register(() => pending.Completion.TrySetResult(ConsentDecision.Denied));
        try
        {
            return await pending.Completion.Task.ConfigureAwait(false);
        }
        finally
        {
            _pending.TryRemove(pending.Request.Id, out _);
        }
    }
}
