using System.Text.Json;
using AzureClub.Shared;

namespace AzureClub.Credit.Agent.Tests;

public class NoAnalystTimeoutTests
{
    private static readonly JsonSerializerOptions Json = new();

    private sealed class WaitingSession : ITurnSession
    {
        public bool Aborted { get; private set; }

        public async Task<T?> SendAsync<T>(string prompt, JsonSerializerOptions json, TimeSpan limit, CancellationToken ct)
        {
            await Task.Delay(Timeout.Infinite, ct);
            return default;
        }

        public Task AbortAsync()
        {
            Aborted = true;
            return Task.CompletedTask;
        }
    }

    private sealed class SessionWithQuestion(CreditAgent.AnalystState state, TimeSpan analystThinkTime, TimeSpan employment) : ITurnSession
    {
        public async Task<T?> SendAsync<T>(string prompt, JsonSerializerOptions json, TimeSpan limit, CancellationToken ct)
        {
            await Task.Delay(employment, ct);
            using (state.WaitingForAnalyst())
                await Task.Delay(analystThinkTime, ct);
            await Task.Delay(employment, ct);
            return (T?)(object)"ok";
        }

        public Task AbortAsync() => Task.CompletedTask;
    }

    [Fact]
    public async Task Turn_without_questions_exceeds_limit_and_is_aborted()
    {
        var inner = new WaitingSession();
        var session = new NoAnalystTimeout(inner, new CreditAgent.AnalystState());

        var result = await session.TurnAsync<string>("p", Json, TimeSpan.FromMilliseconds(400), _ => [], null, CancellationToken.None);

        result.Status.ShouldBe(TurnStatus.Timeout);
        inner.Aborted.ShouldBeTrue();
    }

    [Fact]
    public async Task Analyst_response_time_does_not_count_towards_turn_limit()
    {
        var state = new CreditAgent.AnalystState();
        var inner = new SessionWithQuestion(state, analystThinkTime: TimeSpan.FromMilliseconds(1200), employment: TimeSpan.FromMilliseconds(100));
        var session = new NoAnalystTimeout(inner, state);

        var result = await session.TurnAsync<string>("p", Json, TimeSpan.FromMilliseconds(500), _ => [], null, CancellationToken.None);

        result.Status.ShouldBe(TurnStatus.Ok);
        state.Waiting.ShouldBeGreaterThan(TimeSpan.FromMilliseconds(1000));
    }

    [Fact]
    public async Task Turn_cancellation_by_caller_is_not_a_timeout()
    {
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        var session = new NoAnalystTimeout(new WaitingSession(), new CreditAgent.AnalystState());

        await Should.ThrowAsync<OperationCanceledException>(() =>
            session.TurnAsync<string>("p", Json, TimeSpan.FromSeconds(30), _ => [], null, cancellation.Token));
    }
}
