using System.Collections.Concurrent;
using System.Diagnostics;
using AzureClub.Shared;

namespace AzureClub.P4.Factory;

public interface IWorkerBackend
{
    string Name { get; }

    /// <summary>Przygotowuje środowisko workera i prowadzi jego pierwszą turę; wraca, gdy worker skończył pracę.</summary>
    Task RunAsync(Worker worker, CancellationToken ct);

    /// <summary>Kolejna tura w tej samej sesji workera z uwagami bramki; wraca po zakończeniu tury.</summary>
    Task ReviseAsync(Worker worker, string comments, CancellationToken ct);

    Task<GateResult> RunTestsAsync(Worker worker, CancellationToken ct);

    Task<GateResult> ReviewAsync(Worker worker, CancellationToken ct);

    /// <summary>Po obu bramkach: łatka (kontener) albo potwierdzenie pull requesta (chmura). Zwraca ścieżkę łatki lub null.</summary>
    Task<string?> CreatePatchAsync(Worker worker, CancellationToken ct);

    Task StopAsync(Worker worker);
}

public sealed record StartResult(Worker? Worker, string? Code, string? Refusal);

public sealed record GateRunResult(bool Ok, string Summary, bool Resumed = false, bool Closed = false);

/// <summary>
/// Rejestr workerów i reguły, których model nie może obejść: usługa z listy, jeden aktywny worker na katalog, limit workerów,
/// bramki wykonywane przez host. Narzędzia koordynatora są cienką warstwą nad tą klasą.
/// </summary>
public sealed class WorkerManager : IDisposable
{
    private readonly IWorkerBackend _backend;
    private readonly FactoryOptions _options;
    private readonly TimeProvider _clock;
    private readonly ActivityContext _traceParent;
    private readonly object _lock = new();
    private readonly List<Worker> _workers = [];
    private readonly ConcurrentDictionary<string, Activity> _traces = new();
    private readonly ConcurrentBag<Task> _tasks = [];
    private readonly CancellationTokenSource _cancellation = new();

    public WorkerManager(IWorkerBackend backend, FactoryOptions options, TimeProvider? clock = null, ActivityContext traceParent = default)
    {
        _backend = backend;
        _options = options;
        _clock = clock ?? TimeProvider.System;
        _traceParent = traceParent;
    }

    public FactoryOptions Options => _options;

    public string BackendName => _backend.Name;

    public IReadOnlyList<Worker> Workers
    {
        get
        {
            lock (_lock)
                return [.. _workers];
        }
    }

    public event Action<Worker>? WorkerChanged;

    public event Action<Worker>? WorkerAdded;

    public Worker? Find(string? id)
    {
        lock (_lock)
            return _workers.FirstOrDefault(w => string.Equals(w.Id, id?.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    public StartResult Start(string service, string assignment)
    {
        service = (service ?? "").Trim().ToLowerInvariant();
        Worker worker;
        lock (_lock)
        {
            if (!_options.Services.Contains(service))
                return new StartResult(null, "nieznana_usluga",
                    $"usługa „{service}” nie istnieje; dozwolone: {string.Join(", ", _options.Services)}");
            if (string.IsNullOrWhiteSpace(assignment))
                return new StartResult(null, "brak_zadania", "zadanie nie może być puste");

            var occupant = _workers.FirstOrDefault(w => w.IsActive && w.Service == service);
            if (occupant is not null)
                return new StartResult(null, "katalog_zajety",
                    $"katalog {Worker.ServiceDirectoryOf(service)} ma już aktywnego workera {occupant.Id}; workerzy nie dzielą katalogów");

            if (_workers.Count(w => w.IsActive) >= _options.MaxWorkers)
                return new StartResult(null, "limit_workerow", $"osiągnięto limit {_options.MaxWorkers} aktywnych workerów");

            worker = new Worker(NewId(), service, assignment.Trim(), _backend.Name, _clock);
            worker.Branch = $"fabryka/{service}-{worker.Id}";
            _workers.Add(worker);
        }

        worker.Changed += ReportChange;
        var trace = Telemetry.Source.StartActivity($"worker {service}", ActivityKind.Internal, _traceParent);
        trace?.SetTag("worker.id", worker.Id);
        trace?.SetTag("worker.usluga", service);
        trace?.SetTag("worker.backend", _backend.Name);
        if (trace is not null)
            _traces[worker.Id] = trace;

        WorkerAdded?.Invoke(worker);
        RunInBackground(worker, ct => _backend.RunAsync(worker, ct), trace);
        return new StartResult(worker, null, null);
    }

    public async Task<GateRunResult> RunGateAsync(string workerId, Gate gate, CancellationToken ct = default)
    {
        var worker = Find(workerId);
        if (worker is null)
            return new GateRunResult(false, $"worker „{workerId}” nie istnieje; użyj list_workers");

        await worker.GateLock.WaitAsync(ct);
        try
        {
            if (worker.State != WorkerState.Ready)
                return new GateRunResult(false,
                    $"worker jest w stanie {worker.State.Label()}; bramki działają dopiero po zakończeniu pracy (stan Gotowy)");
            if (gate == Gate.Review && worker.TestsOk != true)
                return new GateRunResult(false, "najpierw bramka testy: recenzja wymaga zaliczonych testów");

            using var trace = Telemetry.Source.StartActivity($"bramka {gate.WireName()}", ActivityKind.Internal,
                _traces.TryGetValue(worker.Id, out var parent) ? parent.Context : _traceParent);
            trace?.SetTag("worker.id", worker.Id);
            trace?.SetTag("worker.usluga", worker.Service);

            worker.Report($"bramka {gate.WireName()}: uruchomiona przez host");
            var result = gate == Gate.Tests
                ? await _backend.RunTestsAsync(worker, ct)
                : await _backend.ReviewAsync(worker, ct);
            result = result with { Summary = Masking.Mask(result.Summary) };
            if (result.Unavailable)
            {
                worker.Report($"bramka {gate.WireName()}: nierozstrzygnięta — {result.Summary}");
                return new GateRunResult(false,
                    $"bramka nierozstrzygnięta, worker nie został wznowiony (to nie jego porażka): {result.Summary}. Spróbuj run_gate ponownie za chwilę.");
            }
            if (gate == Gate.Tests)
                worker.RecordTests(result);
            else
                worker.RecordReview(result);
            trace?.SetTag("bramka.ok", result.Ok);
            worker.Report($"bramka {gate.WireName()}: {(result.Ok ? "zaliczona" : "niezaliczona")} — {result.Summary}");

            if (!result.Ok)
                return ResumeAfterFailure(worker, gate, result);

            if (!(worker.TestsOk == true && worker.ReviewOk == true))
                return new GateRunResult(true, result.Summary);

            var patch = await _backend.CreatePatchAsync(worker, ct);
            worker.PatchFile = patch;
            worker.SetState(WorkerState.Closed, patch is null ? "zadanie zamknięte po obu bramkach" : $"zadanie zamknięte, łatka: {patch}");
            return new GateRunResult(true, result.Summary + (patch is null ? "" : $"; łatka: {patch}"), Closed: true);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            var message = Masking.Mask(e.Message);
            worker.Error = message;
            worker.SetState(WorkerState.Failed, $"błąd bramki: {message}");
            return new GateRunResult(false, $"błąd wykonania bramki: {message}");
        }
        finally
        {
            worker.GateLock.Release();
        }
    }

    private GateRunResult ResumeAfterFailure(Worker worker, Gate gate, GateResult result)
    {
        if (worker.Revisions >= _options.MaxRevisions)
            return new GateRunResult(false, $"{result.Summary} (wyczerpano limit poprawek: {_options.MaxRevisions})");

        worker.Revisions++;
        var comments = gate == Gate.Tests
            ? $"Bramka testów nie przeszła. Wynik hosta:\n{result.Summary}\nPopraw kod i testy w swoim katalogu."
            : $"Recenzent zgłosił uwagi:\n{result.Summary}\nUwzględnij je w swoim katalogu i upewnij się, że testy nadal przechodzą.";
        worker.InvalidateGates(keep: gate);
        worker.SetState(WorkerState.Working, $"poprawka {worker.Revisions}/{_options.MaxRevisions} po bramce {gate.WireName()}");
        RunInBackground(worker, ct => _backend.ReviseAsync(worker, comments, ct), null);
        return new GateRunResult(false, result.Summary, Resumed: true);
    }

    private void RunInBackground(Worker worker, Func<CancellationToken, Task> work, Activity? trace)
    {
        var previous = Activity.Current;
        if (trace is not null)
            Activity.Current = trace;
        try
        {
            _tasks.Add(Task.Run(async () =>
            {
                try
                {
                    await work(_cancellation.Token);
                    if (worker.State is WorkerState.Starting or WorkerState.Working)
                        worker.SetState(WorkerState.Ready, "praca zakończona, czeka na bramki hosta");
                }
                catch (OperationCanceledException) when (_cancellation.IsCancellationRequested)
                {
                }
                catch (Exception e)
                {
                    var message = Masking.Mask(e.Message);
                    worker.Error = message;
                    worker.SetState(WorkerState.Failed, $"błąd: {message}");
                }
            }));
        }
        finally
        {
            Activity.Current = previous;
        }
    }

    private void ReportChange(Worker worker)
    {
        if (worker.State is WorkerState.Closed or WorkerState.Failed or WorkerState.Suspended && _traces.TryRemove(worker.Id, out var trace))
        {
            trace.SetTag("worker.stan", worker.State.Label());
            trace.Dispose();
        }
        WorkerChanged?.Invoke(worker);
    }

    public async Task<bool> WaitForStateAsync(Worker worker, WorkerState state, TimeSpan max, CancellationToken ct = default)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(max);
        try
        {
            while (worker.State != state)
                await Task.Delay(20, limit.Token);
            return true;
        }
        catch (OperationCanceledException)
        {
            return worker.State == state;
        }
    }

    /// <summary>Długie odpytywanie: wraca po zmianie stanu workera albo po upływie czasu.</summary>
    public async Task WaitForChangeAsync(Worker worker, TimeSpan max, CancellationToken ct = default)
    {
        var initial = worker.State;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(max);
        try
        {
            while (worker.State == initial)
                await Task.Delay(200, limit.Token);
        }
        catch (OperationCanceledException)
        {
        }
    }

    public bool AllFinished => Workers.Count > 0 && Workers.All(w => !w.IsActive);

    public async Task StopAllAsync()
    {
        await _cancellation.CancelAsync();
        foreach (var worker in Workers)
        {
            try
            {
                await _backend.StopAsync(worker);
            }
            catch (Exception e)
            {
                worker.Report($"sprzątanie nie powiodło się: {e.Message}");
            }
        }
        try
        {
            await Task.WhenAll(_tasks).WaitAsync(TimeSpan.FromSeconds(30));
        }
        catch (Exception)
        {
            // zadania w tle kończą się z błędem po anulowaniu; stan workerów jest już zapisany
        }
    }

    private string NewId()
    {
        string id;
        do
        {
            id = Convert.ToHexString(Guid.NewGuid().ToByteArray(), 0, 2).ToLowerInvariant();
        }
        while (_workers.Any(w => w.Id == id));
        return id;
    }

    public void Dispose()
    {
        _cancellation.Cancel();
        foreach (var trace in _traces.Values)
            trace.Dispose();
        _cancellation.Dispose();
    }
}
