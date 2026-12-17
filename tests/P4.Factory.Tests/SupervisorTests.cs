namespace AzureClub.P4.Factory.Tests;

public sealed class SupervisorTests
{
    private static Worker WorkingWorker()
    {
        var worker = new Worker("ab12", "catalog", "x", "falszywy");
        worker.SetState(WorkerState.Working);
        return worker;
    }

    [Fact]
    public async Task Silence_longer_than_limit_aborts_session_and_suspends_worker()
    {
        var worker = WorkingWorker();
        var aborts = 0;

        await Supervisor.WatchAsync(worker, () => { aborts++; return Task.CompletedTask; },
            TimeSpan.FromMilliseconds(150), TimeSpan.FromMilliseconds(20), TimeProvider.System, CancellationToken.None);

        aborts.ShouldBe(1);
        worker.State.ShouldBe(WorkerState.Suspended);
        worker.LastEvent!.ShouldContain("brak zdarzeń");
        worker.IsActive.ShouldBeFalse();
    }

    /// <summary>„Teraz” przesuwa test; timery (okres kontroli nadzoru) zostają prawdziwe.</summary>
    private sealed class ManualClock : TimeProvider
    {
        private long _ticks = DateTimeOffset.UnixEpoch.UtcTicks;

        public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);

        public void Advance(TimeSpan o) => Interlocked.Add(ref _ticks, o.Ticks);
    }

    [Fact]
    public async Task Session_events_postpone_suspension()
    {
        // cisza liczona zegarem ręcznym: obciążona maszyna nie wydłuża przerw między zdarzeniami
        var clock = new ManualClock();
        var worker = new Worker("ab12", "catalog", "x", "falszywy", clock);
        worker.SetState(WorkerState.Working);
        var aborts = 0;
        using var end = new CancellationTokenSource();
        var supervisor = Supervisor.WatchAsync(worker, () => { aborts++; return Task.CompletedTask; },
            TimeSpan.FromMilliseconds(300), TimeSpan.FromMilliseconds(20), clock, end.Token);

        for (var i = 0; i < 12; i++)
        {
            clock.Advance(TimeSpan.FromMilliseconds(100));
            worker.Touch();
            await Task.Delay(30);
        }
        await end.CancelAsync();
        await supervisor;

        aborts.ShouldBe(0);
        worker.State.ShouldBe(WorkerState.Working);
    }

    [Fact]
    public async Task Ready_worker_is_not_suspended_despite_silence()
    {
        var worker = WorkingWorker();
        worker.SetState(WorkerState.Ready);
        using var end = new CancellationTokenSource(TimeSpan.FromMilliseconds(400));
        var aborts = 0;

        await Supervisor.WatchAsync(worker, () => { aborts++; return Task.CompletedTask; },
            TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(20), TimeProvider.System, end.Token);

        aborts.ShouldBe(0);
        worker.State.ShouldBe(WorkerState.Ready);
    }
}
