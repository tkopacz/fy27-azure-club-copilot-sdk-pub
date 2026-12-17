namespace AzureClub.P4.Factory;

/// <summary>
/// Nadzór workera: jeśli pracująca sesja nie wyśle żadnego zdarzenia przez zadany czas (domyślnie 5 minut),
/// host przerywa ją (<c>AbortAsync</c>) i oznacza workera jako zawieszonego. Cisza w stanie Gotowy to nie zawieszenie.
/// </summary>
public static class Supervisor
{
    public static async Task WatchAsync(Worker worker, Func<Task> abort, TimeSpan noEventsTimeout, TimeSpan period,
        TimeProvider clock, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && worker.IsActive)
            {
                await Task.Delay(period, clock, ct);
                if (worker.State is not (WorkerState.Starting or WorkerState.Working))
                    continue;

                var silence = clock.GetUtcNow() - worker.LastActivity;
                if (silence < noEventsTimeout)
                    continue;

                worker.SetState(WorkerState.Suspended, $"brak zdarzeń przez {Format(silence)} — przerwanie sesji (AbortAsync)");
                await abort();
                return;
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static string Format(TimeSpan time) =>
        time.TotalMinutes >= 1 ? $"{time.TotalMinutes:0.#} min" : $"{time.TotalSeconds:0.#} s";
}
