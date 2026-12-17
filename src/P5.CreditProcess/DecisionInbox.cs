using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using AzureClub.Shared;

namespace AzureClub.P5.CreditProcess;

/// <summary>Jedna prośba o decyzję człowieka (żądanie RequestPort): treść do wyświetlenia i odpowiedź, na którą czeka proces.</summary>
public sealed class InboxRequest(string id, string applicationId, string port, string contentJson, DateTimeOffset created)
{
    private readonly TaskCompletionSource<string> _response = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public string Id { get; } = id;

    public string ApplicationId { get; } = applicationId;

    public string Port { get; } = port;

    public string ContentJson { get; } = contentJson;

    public DateTimeOffset Created { get; } = created;

    public bool Reminded { get; set; }

    public bool Answered => _response.Task.IsCompleted;

    /// <summary>Odpowiedź w postaci JSON zgodnej z serializacją workflow (kontrakt kształtu odpowiedzi RequestPort).</summary>
    public Task<string> Response => _response.Task;

    internal bool Complete(string json) => _response.TrySetResult(json);
}

/// <summary>
/// Skrzynka decyzji: lista oczekujących próśb dla Razor Pages (<c>/skrzynka</c>) i API. Nie zależy od sposobu wykonania procesu:
/// w pamięci odpowiedź odbiera runner, w wariancie trwałym — pompa Durable Task (zdarzenie zewnętrzne).
/// </summary>
public sealed class DecisionInbox
{
    /// <summary>Odczyt dopuszcza enumy jako tekst albo liczbę; zapis (do workflow) używa liczb, bo tak czyta je Durable Task.</summary>
    public static JsonSerializerOptions ReadOptions { get; } = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) } };

    public static JsonSerializerOptions WorkflowOptions { get; } = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true };

    private readonly ConcurrentDictionary<string, InboxRequest> _requests = new();

    public event Action<InboxRequest>? Added;

    public IReadOnlyList<InboxRequest> Pending => _requests.Values.Where(p => !p.Answered).OrderBy(p => p.Created).ToList();

    public InboxRequest? Get(string id) => _requests.GetValueOrDefault(id);

    public InboxRequest Add(string applicationId, string port, string contentJson, DateTimeOffset? created = null)
    {
        var id = $"{port}-{applicationId}";
        var request = _requests.AddOrUpdate(id,
            _ => new InboxRequest(id, applicationId, port, contentJson, created ?? DateTimeOffset.Now),
            (_, existing) => existing.Answered ? new InboxRequest(id, applicationId, port, contentJson, created ?? DateTimeOffset.Now) : existing);
        Added?.Invoke(request);
        return request;
    }

    /// <summary>Przyjmuje odpowiedź (kształt zależy od portu: decyzja albo akceptacja); zwraca false, gdy prośby nie ma albo już ją zamknięto.</summary>
    public bool Respond(string id, string json)
    {
        if (!_requests.TryGetValue(id, out var request) || request.Answered)
            return false;
        return request.Complete(Normalize(request.Port, json, request.ApplicationId));
    }

    public static string Normalize(string port, string json, string? expectedApplicationId = null)
    {
        if (port == Ports.Acceptance)
        {
            var a = JsonSerializer.Deserialize<Acceptance>(json, ReadOptions) ?? throw new JsonException("Pusta akceptacja.");
            CheckApplication(a.ApplicationId, expectedApplicationId);
            return JsonSerializer.Serialize(a, WorkflowOptions);
        }
        var d = JsonSerializer.Deserialize<Decision>(json, ReadOptions) ?? throw new JsonException("Pusta decyzja.");
        CheckApplication(d.ApplicationId, expectedApplicationId);
        return JsonSerializer.Serialize(d, WorkflowOptions);
    }

    private static void CheckApplication(string? given, string? expected)
    {
        if (expected is not null && given != expected)
            throw new JsonException($"Identyfikator wniosku w odpowiedzi ({given}) nie zgadza się z prośbą ({expected}).");
    }

    public static object Deserialize(string port, string workflowJson) => port == Ports.Acceptance
        ? JsonSerializer.Deserialize<Acceptance>(workflowJson, WorkflowOptions)!
        : JsonSerializer.Deserialize<Decision>(workflowJson, WorkflowOptions)!;
}

/// <summary>Przypomnienie o prośbie bez odpowiedzi po zadanym czasie (2 dni w produkcji, w teście 30 s): wpis w historii i dzienniku.</summary>
public sealed class ReminderService(DecisionInbox inbox, ProcessStore store, TimeSpan after, Microsoft.Extensions.Logging.ILogger<ReminderService> logger) : Microsoft.Extensions.Hosting.BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            Check(DateTimeOffset.Now);
    }

    internal void Check(DateTimeOffset now)
    {
        foreach (var request in inbox.Pending.Where(p => !p.Reminded && now - p.Created >= after))
        {
            request.Reminded = true;
            var waiting = now - request.Created;
            store.SaveReminder(request.ApplicationId, new ReminderEntry(now, request.Port, request.Id, waiting));
            Telemetry.Source.StartActivity("przypomnienie")?.SetTag("proces.port", request.Port).Dispose();
            logger.LogWarning("Przypomnienie: prośba {Id} czeka na decyzję od {Sekundy:0} s.", request.Id, waiting.TotalSeconds);
        }
    }
}
