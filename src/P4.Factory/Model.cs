using System.Collections.Concurrent;
using System.Text.Json.Serialization;

namespace AzureClub.P4.Factory;

/// <summary>
/// Stan workera widoczny dla koordynatora. Do <see cref="Closed"/> przenosi go wyłącznie host, po obu bramkach i utworzeniu łatki
/// (albo pull requesta w backendzie chmurowym).
/// </summary>
public enum WorkerState
{
    [JsonStringEnumMemberName("startuje")] Starting,
    [JsonStringEnumMemberName("pracuje")] Working,
    [JsonStringEnumMemberName("gotowy")] Ready,
    [JsonStringEnumMemberName("zawieszony")] Suspended,
    [JsonStringEnumMemberName("blad")] Failed,
    [JsonStringEnumMemberName("zamkniety")] Closed,
}

/// <summary>Nazwy stanów widoczne w widoku, komunikatach i telemetrii (kontrakt z koordynatorem i testami).</summary>
public static class WorkerStateNames
{
    public static string Label(this WorkerState state) => state switch
    {
        WorkerState.Starting => "Startuje",
        WorkerState.Working => "Pracuje",
        WorkerState.Ready => "Gotowy",
        WorkerState.Suspended => "Zawieszony",
        WorkerState.Failed => "Blad",
        WorkerState.Closed => "Zamkniety",
        _ => state.ToString(),
    };
}

public enum Gate
{
    Tests,
    Review,
}

/// <summary>Nazwy bramek w narzędziu run_gate, nazwach aktywności i komunikatach: „testy” i „recenzja”.</summary>
public static class GateNames
{
    public static string WireName(this Gate gate) => gate switch
    {
        Gate.Tests => "testy",
        Gate.Review => "recenzja",
        _ => gate.ToString().ToLowerInvariant(),
    };

    public static bool TryParse(string? name, out Gate gate)
    {
        foreach (var candidate in Enum.GetValues<Gate>())
        {
            if (string.Equals(candidate.WireName(), name?.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                gate = candidate;
                return true;
            }
        }
        gate = default;
        return false;
    }
}

/// <param name="Unavailable">Bramka nie mogła wydać werdyktu (np. GitHub chwilowo niedostępny): to nie jest porażka workera, więc host go nie wznawia i nie zapisuje wyniku.</param>
public sealed record GateResult(bool Ok, string Summary, ReviewVerdict? Verdict = null, bool Unavailable = false);

/// <summary>Werdykt recenzenta w formie ustalonej schematem: <c>{ "werdykt": "ok" | "uwagi", "uwagi": [...] }</c>.</summary>
public sealed record ReviewVerdict(
    [property: JsonPropertyName("werdykt")] string Verdict,
    [property: JsonPropertyName("uwagi")] IReadOnlyList<string> Comments)
{
    public const string Ok = "ok";
    public const string WithComments = "uwagi";
}

public sealed record WorkerEvent(DateTimeOffset Time, string Description);

/// <summary>Stan jednego workera (kontenerowego albo chmurowego); aktualizowany z dziennika zdarzeń jego sesji.</summary>
public sealed class Worker
{
    public const int EventCapacity = 12;

    private readonly ConcurrentQueue<WorkerEvent> _events = new();
    private readonly TimeProvider _clock;
    private readonly object _lock = new();
    private WorkerState _state = WorkerState.Starting;
    private string[] _changedFiles = [];
    private string? _error;
    private DateTimeOffset _lastActivity;

    public Worker(string id, string service, string assignment, string backend, TimeProvider? clock = null)
    {
        Id = id;
        Service = service;
        Assignment = assignment;
        Backend = backend;
        _clock = clock ?? TimeProvider.System;
        _lastActivity = _clock.GetUtcNow();
    }

    public string Id { get; }

    public string Service { get; }

    public string Assignment { get; }

    public string Backend { get; }

    /// <summary>Katalog usługi względem korzenia repozytorium: workerzy nie dzielą katalogów.</summary>
    public string ServiceDirectory => ServiceDirectoryOf(Service);

    public static string ServiceDirectoryOf(string service) => $"services/{service}";

    public WorkerState State => _state;

    public bool IsActive => _state is WorkerState.Starting or WorkerState.Working or WorkerState.Ready;

    public string? LastEvent { get; private set; }

    /// <summary>Czas ostatniego zdarzenia sesji (dowolnego); podstawa nadzoru „brak zdarzeń przez 5 minut”.</summary>
    public DateTimeOffset LastActivity
    {
        get
        {
            lock (_lock)
                return _lastActivity;
        }
    }

    public string? Branch { get; set; }

    public string? PrUrl { get; set; }

    public string? LinkMissionControl { get; set; }

    public string? PatchFile { get; set; }

    public string? Error
    {
        get => _error;
        set => _error = value is null ? null : Masking.Mask(value);
    }

    public int Revisions { get; set; }

    public IReadOnlyList<string> ChangedFiles => _changedFiles;

    public bool? TestsOk { get; private set; }

    public string? TestsSummary { get; private set; }

    public bool? ReviewOk { get; private set; }

    public string? ReviewSummary { get; private set; }

    public ReviewVerdict? Verdict { get; private set; }

    public IReadOnlyCollection<WorkerEvent> RecentEvents => _events;

    /// <summary>Bramki jednego workera wykonują się pojedynczo.</summary>
    public SemaphoreSlim GateLock { get; } = new(1, 1);

    public event Action<Worker>? Changed;

    /// <summary>Zamknięty, zawieszony i błąd są stanami końcowymi: spóźnione zdarzenia sesji ich nie cofają.</summary>
    public bool SetState(WorkerState state, string? description = null)
    {
        lock (_lock)
        {
            if (_state is WorkerState.Closed or WorkerState.Suspended or WorkerState.Failed)
                return false;
            _state = state;
        }
        if (description is not null)
            Report(description);
        else
            Changed?.Invoke(this);
        return true;
    }

    /// <summary>Rejestruje dowolne zdarzenie sesji jako oznakę życia, bez wpisu w widoku.</summary>
    public void Touch()
    {
        lock (_lock)
            _lastActivity = _clock.GetUtcNow();
    }

    public void Report(string description)
    {
        description = Masking.Mask(description);
        var time = _clock.GetUtcNow();
        lock (_lock)
        {
            LastEvent = description;
            _lastActivity = time;
        }
        _events.Enqueue(new WorkerEvent(time, description));
        while (_events.Count > EventCapacity && _events.TryDequeue(out _))
        {
        }
        Changed?.Invoke(this);
    }

    public void SetChangedFiles(IEnumerable<string> files)
    {
        _changedFiles = [.. files];
        Changed?.Invoke(this);
    }

    public void RecordTests(GateResult result)
    {
        TestsOk = result.Ok;
        TestsSummary = Masking.Mask(result.Summary);
        Changed?.Invoke(this);
    }

    public void RecordReview(GateResult result)
    {
        ReviewOk = result.Ok;
        ReviewSummary = Masking.Mask(result.Summary);
        Verdict = result.Verdict is null
            ? null
            : result.Verdict with { Comments = [.. (result.Verdict.Comments ?? []).Select(Masking.Mask)] };
        Changed?.Invoke(this);
    }

    /// <summary>Po poprawkach wynik bramki, która właśnie nie przeszła, zostaje widoczny, a pozostałe wyniki są nieaktualne.</summary>
    public void InvalidateGates(Gate? keep = null)
    {
        if (keep != Gate.Tests)
        {
            TestsOk = null;
            TestsSummary = null;
        }
        if (keep != Gate.Review)
        {
            ReviewOk = null;
            ReviewSummary = null;
            Verdict = null;
        }
        Changed?.Invoke(this);
    }
}
