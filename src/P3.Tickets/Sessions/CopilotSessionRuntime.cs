using System.Collections.Concurrent;
using AzureClub.Shared;
using AzureClub.Tickets.Data;
using AzureClub.Tickets.Storage;
using AzureClub.Tickets.Tools;
using Azure.Storage.Blobs;
using Microsoft.Copilot;
using Microsoft.Copilot.Rpc;
using Microsoft.Extensions.Logging;

namespace AzureClub.Tickets.Sessions;

/// <summary>
/// Jedyne miejsce, które dotyka runtime Copilota: jeden <see cref="CopilotClient"/> na instancję, stan sesji w blobach (sessionFs),
/// wznowienie sesji po padzie innej instancji (<c>ResumeSessionAsync</c> z ponownie podanymi narzędziami, OnRequest i providerem).
/// </summary>
public sealed class CopilotSessionRuntime(
    P3Options options, AppOptions appOptions, ShopData data, ReturnsRegistry returns, ConsentBroker broker, SessionOwners owners,
    EventStream stream, BlobContainerClient container, ILogger<CopilotSessionRuntime> log) : ISessionRuntime, IAsyncDisposable
{
    private sealed record CachedSession(CopilotSession Session, IDisposable Subscription);

    private readonly SemaphoreSlim _start = new(1, 1);
    private readonly ConcurrentDictionary<string, CachedSession> _sessions = new();
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new();
    private readonly ConcurrentDictionary<string, bool> _deleted = new();
    private readonly ConcurrentDictionary<string, long> _deletionChecks = new();
    private CopilotFactory? _factory;

    public async Task CreateAsync(SessionContext ctx, CancellationToken ct)
    {
        var factory = await GetFactoryAsync(ct);
        using var sessionLock = await LockAsync(ctx.SessionId, ct);
        var session = await factory.Client.CreateSessionAsync(CreateOptions(factory, ctx), ct);
        Remember(ctx, session);
        log.LogInformation("Utworzono sesję {SessionId} (tenant {Tenant}, klient {UserId}).", ctx.SessionId, ctx.Tenant, ctx.UserId);
    }

    public async Task<IReadOnlyList<HistoryMessage>> OpenAsync(SessionContext ctx, CancellationToken ct) =>
        await WithResumeAsync(ctx, async session => History(await session.GetEventsAsync(ct)), ct);

    public async Task<string?> SendAsync(SessionContext ctx, string text, bool wait, CancellationToken ct)
    {
        var timeout = TimeSpan.FromSeconds(appOptions.Limits.TurnTimeoutSeconds + options.Consent.TimeoutSeconds);
        return await WithResumeAsync(ctx, async session =>
        {
            stream.Publish(ctx.SessionId, new UiEvent("tura", new { stan = "start" }));
            if (!wait)
            {
                await session.SendAsync(text, ct);
                return null;
            }
            var answer = await session.SendAndWaitAsync(text, timeout, ct);
            return answer?.Data.Content;
        }, ct);
    }

    public async Task DeleteAsync(SessionContext ctx, CancellationToken ct)
    {
        _deleted[ctx.SessionId] = true;
        owners.MarkDeleted(ctx.SessionId);
        try
        {
            await DeleteStateAsync(ctx, ct);
        }
        catch
        {
            // Niedokończone usuwanie nie może po cichu odebrać sesji zapisów: sesja zostaje zarejestrowana, więc wraca do normalnej pracy.
            _deleted.TryRemove(ctx.SessionId, out _);
            owners.UnmarkDeleted(ctx.SessionId);
            throw;
        }
    }

    private async Task DeleteStateAsync(SessionContext ctx, CancellationToken ct)
    {
        broker.CancelSession(ctx.SessionId);
        Forget(ctx.SessionId);

        var factory = await GetFactoryAsync(ct);
        try
        {
            await factory.Client.DeleteSessionAsync(ctx.SessionId, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogWarning(e, "Runtime nie usunął sesji {SessionId} (być może nie istniała); czyszczę same bloby.", ctx.SessionId);
        }

        var deletedCount = await new BlobSessionFs(container, ctx.Tenant, ctx.SessionId).DeleteAllAsync(ct);
        log.LogInformation("Usunięto sesję {SessionId}: {Liczba} blobów pod prefiksem {Prefiks}.", ctx.SessionId, deletedCount, BlobFileSystem.Prefix(ctx.Tenant, ctx.SessionId));
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var id in _sessions.Keys.ToList()) Forget(id);
        if (_factory is not null) await _factory.DisposeAsync();
        _start.Dispose();
    }

    private async Task<T> WithResumeAsync<T>(SessionContext ctx, Func<CopilotSession, Task<T>> operation, CancellationToken ct)
    {
        var session = await GetSessionAsync(ctx, ct);
        try
        {
            return await operation(session);
        }
        catch (Exception e) when (e is not (OperationCanceledException or TimeoutException))
        {
            // Sesja w pamięci mogła zostać zwolniona po bezczynności albo runtime ją utracił: jedno ponowne wznowienie ze stanu w blobach.
            log.LogWarning(e, "Operacja na sesji {SessionId} nie powiodła się; wznawiam sesję i ponawiam.", ctx.SessionId);
            Forget(ctx.SessionId);
            return await operation(await GetSessionAsync(ctx, ct));
        }
    }

    private async Task<CopilotSession> GetSessionAsync(SessionContext ctx, CancellationToken ct)
    {
        if (_sessions.TryGetValue(ctx.SessionId, out var existing)) return existing.Session;

        var factory = await GetFactoryAsync(ct);
        using var sessionLock = await LockAsync(ctx.SessionId, ct);
        if (_sessions.TryGetValue(ctx.SessionId, out existing)) return existing.Session;

        var session = await factory.Client.ResumeSessionAsync(ctx.SessionId, ResumeOptions(CreateOptions(factory, ctx)), ct);
        Remember(ctx, session);
        if (session.TranscriptRecovery is { } recovery)
            log.LogWarning("Dziennik sesji {SessionId} był uszkodzony i został naprawiony: {Naprawa}", ctx.SessionId, recovery);
        log.LogInformation("Wznowiono sesję {SessionId} ze stanu w blobach.", ctx.SessionId);
        return session;
    }

    private CreateSessionOptions CreateOptions(CopilotFactory factory, SessionContext ctx)
    {
        var customer = data.Customers.FirstOrDefault(k => k.Id == ctx.UserId);
        var guidelines = $"Zalogowany klient: {customer?.FirstName} {customer?.LastName} (identyfikator: {ctx.UserId}). Rozmawiasz wyłącznie z tym klientem.";
        var onRequest = PermissionPolicy.For(ctx.SessionId, broker, request => stream.Publish(ctx.SessionId, new UiEvent("zgoda", new
        {
            id = request.Id,
            narzedzie = request.ToolName,
            opis = request.Description,
            argumenty = request.Arguments,
            limitSekund = options.Consent.TimeoutSeconds,
        })));

        var sessionOptions = factory.SessionOptions(
            new ShopTools(data, returns).ForCustomer(ctx.UserId),
            SystemPrompt.Customize(Prompts.Load("obsluga-klienta"), guidelines),
            onRequest);
        sessionOptions.SessionId = ctx.SessionId;
        sessionOptions.Events = new SessionEventOptions { Streaming = true };
        sessionOptions.State = new SessionStateOptions { CreateSessionFsProvider = _ => NewProvider(ctx.Tenant, ctx.SessionId) };
        return sessionOptions;
    }

    // ResumeSessionOptions nie dziedziczy ustawień z tworzenia: narzędzia, OnRequest i provider trzeba podać ponownie.
    private static ResumeSessionOptions ResumeOptions(CreateSessionOptions o) => new()
    {
        Model = o.Model,
        EnableConfigDiscovery = o.EnableConfigDiscovery,
        SystemMessage = o.SystemMessage,
        Tools = o.Tools,
        Permissions = o.Permissions,
        Events = o.Events,
        State = o.State,
        Execution = o.Execution,
    };

    private async Task<CopilotFactory> GetFactoryAsync(CancellationToken ct)
    {
        if (_factory is not null) return _factory;
        await _start.WaitAsync(ct);
        try
        {
            if (_factory is not null) return _factory;
            RuntimeEnvironment.PrepareInProcessRuntime(message => log.LogWarning("{Komunikat}", message));
            var directory = appOptions.Model.DataDirectory ?? CopilotFactory.DefaultDataDirectory();
            Directory.CreateDirectory(directory);

            var factory = new CopilotFactory(appOptions, new CopilotClientOptions
            {
                Mode = CopilotClientMode.Empty,
                Runtime = RuntimeConnection.ForInProcess(directory, options.IdleSeconds),
                SessionFs = new SessionFsConfig
                {
                    InitialWorkingDirectory = "/work",
                    SessionStatePath = "/state",
                    Conventions = SessionFsSetProviderConventions.Posix,
                },
                ResolveSessionFsProvider = id => NewProvider(TenantFromId(id), id),
            }, log);
            await container.CreateIfNotExistsAsync(cancellationToken: ct);
            await factory.Client.StartAsync(ct);
            _factory = factory;
            return factory;
        }
        finally
        {
            _start.Release();
        }
    }

    private BlobSessionFs NewProvider(string tenant, string sessionId) =>
        new(container, tenant, sessionId, () => IsSessionDeleted(sessionId));

    // Znacznik usunięcia jest wspólny (SQLite), bo runtime innej instancji może jeszcze dopisać events.jsonl; odczyt wspólnego znacznika jest ograniczony do co 2 s.
    private bool IsSessionDeleted(string sessionId)
    {
        if (_deleted.ContainsKey(sessionId)) return true;
        var now = Environment.TickCount64;
        if (_deletionChecks.TryGetValue(sessionId, out var last) && now - last < 2000) return false;
        _deletionChecks[sessionId] = now;
        if (!owners.IsDeleted(sessionId)) return false;
        _deleted[sessionId] = true;
        return true;
    }

    private static string TenantFromId(string id) =>
        SessionIds.Parse(id)?.Tenant ?? throw new InvalidOperationException($"Identyfikator sesji poza schematem tenant-użytkownik-guid: {id}");

    private async Task<IDisposable> LockAsync(string sessionId, CancellationToken ct)
    {
        var semaphore = _locks.GetOrAdd(sessionId, _ => new SemaphoreSlim(1, 1));
        await semaphore.WaitAsync(ct);
        return new Releaser(semaphore);
    }

    private sealed class Releaser(SemaphoreSlim semaphore) : IDisposable
    {
        public void Dispose() => semaphore.Release();
    }

    private void Remember(SessionContext ctx, CopilotSession session)
    {
        var toolNames = new ConcurrentDictionary<string, string>();
        var subscription = session.On<SessionEvent>(evt => Forward(ctx, toolNames, evt));
        if (_sessions.TryRemove(ctx.SessionId, out var previous)) previous.Subscription.Dispose();
        _sessions[ctx.SessionId] = new CachedSession(session, subscription);
    }

    private void Forget(string sessionId)
    {
        if (!_sessions.TryRemove(sessionId, out var entry)) return;
        entry.Subscription.Dispose();
        _ = entry.Session.DisposeAsync().AsTask().ContinueWith(
            t => log.LogDebug(t.Exception, "Zwolnienie sesji {SessionId} zakończone błędem.", sessionId), TaskContinuationOptions.OnlyOnFaulted);
    }

    private void Forward(SessionContext ctx, ConcurrentDictionary<string, string> toolNames, SessionEvent evt)
    {
        UiEvent? ui = evt switch
        {
            AssistantMessageDeltaEvent d => new("delta", new { tekst = d.Data.DeltaContent }),
            AssistantMessageEvent m when !string.IsNullOrWhiteSpace(m.Data.Content) => new("wiadomosc", new { tekst = m.Data.Content }),
            ToolExecutionStartEvent s => RecordToolStart(toolNames, s),
            ToolExecutionCompleteEvent k => new("narzedzie", new
            {
                faza = "koniec",
                nazwa = toolNames.TryGetValue(k.Data.ToolCallId ?? "", out var name) ? name : null,
                sukces = k.Data.Success,
            }),
            SessionIdleEvent => new("bezczynnosc", new { }),
            SessionErrorEvent e => new("blad", new { komunikat = e.Data.Message }),
            _ => null,
        };
        if (ui is not null) stream.Publish(ctx.SessionId, ui);
    }

    private static UiEvent RecordToolStart(ConcurrentDictionary<string, string> names, ToolExecutionStartEvent evt)
    {
        if (evt.Data.ToolCallId is { } id && evt.Data.ToolName is { } name) names[id] = name;
        return new("narzedzie", new { faza = "start", nazwa = evt.Data.ToolName, argumenty = evt.Data.Arguments });
    }

    private static IReadOnlyList<HistoryMessage> History(IReadOnlyList<SessionEvent> events)
    {
        var result = new List<HistoryMessage>();
        foreach (var evt in events)
        {
            switch (evt)
            {
                case UserMessageEvent u when !string.IsNullOrWhiteSpace(u.Data.Content):
                    result.Add(new HistoryMessage("user", u.Data.Content));
                    break;
                case AssistantMessageEvent a when !string.IsNullOrWhiteSpace(a.Data.Content):
                    result.Add(new HistoryMessage("assistant", a.Data.Content));
                    break;
            }
        }
        return result;
    }
}
