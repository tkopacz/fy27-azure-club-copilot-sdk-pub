using System.Diagnostics;
using System.Text.Json;
using AzureClub.Shared;

namespace AzureClub.Credit.Agent;

/// <summary>
/// Limit czasu tury (<c>Limity:TuraSekundy</c>) bez czasu, który człowiek spędził na odpowiedzi do <c>ask_user</c>:
/// limit liczy pracę agenta i narzędzi, a nie namysł analityka. Po przekroczeniu <see cref="TypedTurn"/> przerywa turę (<c>AbortAsync</c>).
/// </summary>
internal sealed class NoAnalystTimeout(ITurnSession inner, CreditAgent.AnalystState state) : ITurnSession
{
    // limit pilnuje ten wrapper, a nie SendAndWaitAsync (jego limit liczyłby też czas odpowiedzi analityka)
    private static readonly TimeSpan InternalLimit = TimeSpan.FromHours(4);

    private static readonly TimeSpan CheckInterval = TimeSpan.FromMilliseconds(250);

    public async Task<T?> SendAsync<T>(string prompt, JsonSerializerOptions json, TimeSpan limit, CancellationToken ct)
    {
        using var exceeded = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var end = new CancellationTokenSource();
        var clock = Stopwatch.StartNew();
        var initialWait = state.Waiting;
        var supervision = Supervise(limit, clock, initialWait, exceeded, end.Token);

        try
        {
            return await inner.SendAsync<T>(prompt, json, InternalLimit, exceeded.Token);
        }
        finally
        {
            await end.CancelAsync();
            await supervision;
        }
    }

    public Task AbortAsync() => inner.AbortAsync();

    private async Task Supervise(TimeSpan limit, Stopwatch clock, TimeSpan initialWait, CancellationTokenSource exceeded, CancellationToken end)
    {
        try
        {
            while (true)
            {
                var employment = clock.Elapsed - (state.Waiting - initialWait);
                var remaining = limit - employment;
                if (remaining <= TimeSpan.Zero)
                {
                    await exceeded.CancelAsync();
                    return;
                }
                await Task.Delay(remaining < CheckInterval ? remaining : CheckInterval, end);
            }
        }
        catch (OperationCanceledException) when (end.IsCancellationRequested)
        {
        }
    }
}
