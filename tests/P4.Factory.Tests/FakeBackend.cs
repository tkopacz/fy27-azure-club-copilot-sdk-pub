using AzureClub.P4.Factory;

namespace AzureClub.P4.Factory.Tests;

/// <summary>Programowalny backend: pozwala sterować przebiegiem workera i wynikami bramek bez kontenerów i modelu.</summary>
internal sealed class FakeBackend : IWorkerBackend
{
    public string Name => "falszywy";

    public TaskCompletionSource WorkDone { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Func<Worker, GateResult> Tests { get; set; } = _ => new GateResult(true, "przeszło 3, nie przeszło 0");

    public Func<Worker, GateResult> Review { get; set; } = _ => new GateResult(true, "werdykt: ok");

    public List<string> Revisions { get; } = [];

    public List<string> Calls { get; } = [];

    public Exception? StartError { get; set; }

    public async Task RunAsync(Worker worker, CancellationToken ct)
    {
        Calls.Add("uruchom:" + worker.Service);
        if (StartError is not null)
            throw StartError;
        worker.SetState(WorkerState.Working, "tura rozpoczęta");
        await WorkDone.Task.WaitAsync(ct);
    }

    public Task ReviseAsync(Worker worker, string comments, CancellationToken ct)
    {
        Revisions.Add(comments);
        return Task.CompletedTask;
    }

    public Task<GateResult> RunTestsAsync(Worker worker, CancellationToken ct)
    {
        Calls.Add("testy:" + worker.Service);
        return Task.FromResult(Tests(worker));
    }

    public Task<GateResult> ReviewAsync(Worker worker, CancellationToken ct)
    {
        Calls.Add("recenzja:" + worker.Service);
        return Task.FromResult(Review(worker));
    }

    public Task<string?> CreatePatchAsync(Worker worker, CancellationToken ct)
    {
        Calls.Add("latka:" + worker.Service);
        return Task.FromResult<string?>($"out/{worker.Service}.patch");
    }

    public Task StopAsync(Worker worker)
    {
        Calls.Add("zakoncz:" + worker.Service);
        return Task.CompletedTask;
    }
}
