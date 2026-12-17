using System.Collections.Concurrent;
using System.Diagnostics;
using AzureClub.P4.Factory;
using AzureClub.Shared;

namespace AzureClub.P4.Factory.Tests;

public sealed class WorkerManagerTests
{
    private static WorkerManager Manager(FakeBackend backend, Action<FactoryOptions>? configure = null)
    {
        var options = new FactoryOptions();
        configure?.Invoke(options);
        return new WorkerManager(backend, options);
    }

    private static async Task<Worker> ReadyWorkerAsync(WorkerManager manager, FakeBackend backend, string service = "catalog")
    {
        var result = manager.Start(service, "dodaj nagłówki");
        var worker = result.Worker!;
        backend.WorkDone.TrySetResult();
        await manager.WaitForStateAsync(worker, WorkerState.Ready, TimeSpan.FromSeconds(5));
        return worker;
    }

    [Fact]
    public void Start_refuses_service_outside_the_four()
    {
        using var manager = Manager(new FakeBackend());

        var result = manager.Start("faktury", "cokolwiek");

        result.Worker.ShouldBeNull();
        result.Code.ShouldBe("nieznana_usluga");
        result.Refusal!.ShouldContain("catalog");
    }

    [Fact]
    public void Start_refuses_when_another_active_worker_has_same_directory()
    {
        using var manager = Manager(new FakeBackend());

        var first = manager.Start("cart", "zadanie A");
        var second = manager.Start("cart", "zadanie B");

        first.Worker.ShouldNotBeNull();
        second.Worker.ShouldBeNull();
        second.Code.ShouldBe("katalog_zajety");
        second.Refusal!.ShouldContain(first.Worker!.Id);
        manager.Workers.Count.ShouldBe(1);
    }

    [Fact]
    public async Task Directory_returns_to_pool_when_previous_worker_is_inactive()
    {
        var backend = new FakeBackend { StartError = new InvalidOperationException("brak obrazu") };
        using var manager = Manager(backend);

        var first = manager.Start("cart", "zadanie A").Worker!;
        await manager.WaitForStateAsync(first, WorkerState.Failed, TimeSpan.FromSeconds(5));
        var second = manager.Start("cart", "zadanie B");

        first.Error!.ShouldContain("brak obrazu");
        second.Worker.ShouldNotBeNull();
    }

    [Fact]
    public void Start_respects_worker_limit()
    {
        using var manager = Manager(new FakeBackend(), o => o.MaxWorkers = 2);

        manager.Start("catalog", "a").Worker.ShouldNotBeNull();
        manager.Start("cart", "b").Worker.ShouldNotBeNull();
        var third = manager.Start("orders", "c");

        third.Worker.ShouldBeNull();
        third.Code.ShouldBe("limit_workerow");
    }

    [Fact]
    public void Start_refuses_empty_assignment()
    {
        using var manager = Manager(new FakeBackend());

        manager.Start("catalog", "  ").Code.ShouldBe("brak_zadania");
    }

    [Fact]
    public async Task Parallel_starts_of_same_service_yield_exactly_one_worker()
    {
        using var manager = Manager(new FakeBackend());

        var results = await Task.WhenAll(Enumerable.Range(0, 16).Select(i => Task.Run(() => manager.Start("payments", $"z{i}"))));

        results.Count(w => w.Worker is not null).ShouldBe(1);
        results.Count(w => w.Code == "katalog_zajety").ShouldBe(15);
    }

    [Fact]
    public async Task Gate_refuses_while_worker_is_still_working()
    {
        var backend = new FakeBackend();
        using var manager = Manager(backend);
        var worker = manager.Start("catalog", "x").Worker!;
        await manager.WaitForStateAsync(worker, WorkerState.Working, TimeSpan.FromSeconds(5));

        var result = await manager.RunGateAsync(worker.Id, Gate.Tests);

        result.Ok.ShouldBeFalse();
        result.Summary.ShouldContain("Pracuje");
        backend.Calls.ShouldNotContain("testy:catalog");
    }

    [Fact]
    public async Task Review_requires_tests_to_pass_first()
    {
        var backend = new FakeBackend();
        using var manager = Manager(backend);
        var worker = await ReadyWorkerAsync(manager, backend);

        var result = await manager.RunGateAsync(worker.Id, Gate.Review);

        result.Ok.ShouldBeFalse();
        result.Summary.ShouldContain("testy");
        backend.Calls.ShouldNotContain("recenzja:catalog");
    }

    [Fact]
    public async Task Task_closes_only_after_both_gates_and_patch_creation()
    {
        var backend = new FakeBackend();
        using var manager = Manager(backend);
        var worker = await ReadyWorkerAsync(manager, backend);

        var tests = await manager.RunGateAsync(worker.Id, Gate.Tests);
        worker.State.ShouldBe(WorkerState.Ready);
        var review = await manager.RunGateAsync(worker.Id, Gate.Review);

        tests.Ok.ShouldBeTrue();
        review.Ok.ShouldBeTrue();
        worker.State.ShouldBe(WorkerState.Closed);
        worker.PatchFile.ShouldBe("out/catalog.patch");
        backend.Calls.ShouldContain("latka:catalog");
    }

    [Fact]
    public async Task Model_claim_of_passing_tests_does_not_close_task_when_gate_failed()
    {
        var backend = new FakeBackend { Tests = _ => new GateResult(false, "nie przeszło 2") };
        using var manager = Manager(backend);
        var worker = await ReadyWorkerAsync(manager, backend);
        worker.Report("asystent: wszystkie testy przechodzą, zadanie zakończone");

        var result = await manager.RunGateAsync(worker.Id, Gate.Tests);

        result.Ok.ShouldBeFalse();
        worker.State.ShouldNotBe(WorkerState.Closed);
        worker.TestsOk.ShouldBe(false);
        worker.PatchFile.ShouldBeNull();
    }

    [Fact]
    public async Task Gate_without_verdict_does_not_resume_worker_or_record_result()
    {
        var backend = new FakeBackend { Tests = _ => new GateResult(false, "GitHub niedostępny (HTTP 502)", Unavailable: true) };
        using var manager = Manager(backend);
        var worker = await ReadyWorkerAsync(manager, backend);

        var result = await manager.RunGateAsync(worker.Id, Gate.Tests);

        result.Ok.ShouldBeFalse();
        result.Resumed.ShouldBeFalse();
        result.Summary.ShouldContain("502");
        result.Summary.ShouldContain("run_gate");
        worker.Revisions.ShouldBe(0, "chwilowy błąd GitHub nie zużywa limitu poprawek");
        backend.Revisions.ShouldBeEmpty();
        worker.State.ShouldBe(WorkerState.Ready);
        worker.TestsOk.ShouldBeNull();
    }

    [Fact]
    public async Task Gate_execution_error_does_not_leak_token_to_coordinator()
    {
        const string token = "ghp_0123456789abcdefghijklmnopqrstuvwxyzAB";
        var backend = new FakeBackend { Tests = _ => throw new InvalidOperationException($"podman: Authorization {token}") };
        using var manager = Manager(backend);
        var worker = await ReadyWorkerAsync(manager, backend);

        var result = await manager.RunGateAsync(worker.Id, Gate.Tests);

        result.Summary.ShouldNotContain(token);
        worker.Error.ShouldNotBeNull().ShouldNotContain(token);
    }

    [Fact]
    public async Task Failed_gate_resumes_worker_with_comments_up_to_revision_limit()
    {
        var backend = new FakeBackend { Tests = _ => new GateResult(false, "Assert.Equal() Failure: oczekiwano CSP") };
        using var manager = Manager(backend, o => o.MaxRevisions = 1);
        var worker = await ReadyWorkerAsync(manager, backend);

        var first = await manager.RunGateAsync(worker.Id, Gate.Tests);
        await manager.WaitForStateAsync(worker, WorkerState.Ready, TimeSpan.FromSeconds(5));
        var second = await manager.RunGateAsync(worker.Id, Gate.Tests);

        first.Resumed.ShouldBeTrue();
        backend.Revisions.Count.ShouldBe(1);
        backend.Revisions[0].ShouldContain("oczekiwano CSP");
        second.Resumed.ShouldBeFalse();
        second.Summary.ShouldContain("limit poprawek");
    }

    [Fact]
    public async Task Gates_of_one_worker_do_not_run_in_parallel()
    {
        var backend = new FakeBackend();
        using var manager = Manager(backend);
        var worker = await ReadyWorkerAsync(manager, backend);

        var results = await Task.WhenAll(
            manager.RunGateAsync(worker.Id, Gate.Tests),
            manager.RunGateAsync(worker.Id, Gate.Tests));

        backend.Calls.Count(w => w == "testy:catalog").ShouldBe(2);
        results.ShouldAllBe(w => w.Ok);
    }

    [Fact]
    public async Task Worker_and_its_gates_belong_to_one_coordinator_trace()
    {
        var started = new ConcurrentQueue<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == Telemetry.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStarted = started.Enqueue
        };
        ActivitySource.AddActivityListener(listener);
        using var root = Telemetry.Source.StartActivity("fabryka poprawek")!;
        var backend = new FakeBackend();
        using var manager = new WorkerManager(backend, new FactoryOptions(), traceParent: root.Context);
        var worker = await ReadyWorkerAsync(manager, backend);

        await manager.RunGateAsync(worker.Id, Gate.Tests);
        await manager.RunGateAsync(worker.Id, Gate.Review);

        var traces = started.Where(a => a.GetTagItem("worker.id") as string == worker.Id).ToList();
        traces.Select(a => a.OperationName).ShouldBe(["worker catalog", "bramka testy", "bramka recenzja"], ignoreOrder: true);
        traces.ShouldAllBe(a => a.TraceId == root.TraceId);
        traces.Single(a => a.OperationName == "worker catalog").ParentSpanId.ShouldBe(root.SpanId);
        var workerSpan = traces.Single(a => a.OperationName == "worker catalog").SpanId;
        traces.Where(a => a.OperationName.StartsWith("bramka")).ShouldAllBe(a => a.ParentSpanId == workerSpan);
    }

    [Fact]
    public async Task Unknown_worker_is_rejected()
    {
        using var manager = Manager(new FakeBackend());

        var result = await manager.RunGateAsync("brak", Gate.Tests);

        result.Ok.ShouldBeFalse();
        result.Summary.ShouldContain("nie istnieje");
    }

    [Fact]
    public async Task Suspended_worker_does_not_resume_after_late_event()
    {
        var backend = new FakeBackend();
        using var manager = Manager(backend);
        var worker = manager.Start("catalog", "x").Worker!;
        await manager.WaitForStateAsync(worker, WorkerState.Working, TimeSpan.FromSeconds(5));

        worker.SetState(WorkerState.Suspended, "brak zdarzeń przez 5 min");
        worker.SetState(WorkerState.Working, "spóźnione zdarzenie");

        worker.State.ShouldBe(WorkerState.Suspended);
        worker.IsActive.ShouldBeFalse();
    }
}
