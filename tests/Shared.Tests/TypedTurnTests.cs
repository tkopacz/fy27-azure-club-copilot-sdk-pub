using System.Text.Json;
using AzureClub.Shared;

namespace Shared.Tests;

public class TypedTurnTests
{
    private sealed record SumResult(int Sum);

    private sealed class FakeSession(params Func<string, Task<object?>>[] responses) : ITurnSession
    {
        private int _index;

        public List<string> Prompts { get; } = [];

        public int Aborts { get; private set; }

        public async Task<T?> SendAsync<T>(string prompt, JsonSerializerOptions json, TimeSpan timeout, CancellationToken ct)
        {
            Prompts.Add(prompt);
            return (T?)await responses[_index++](prompt);
        }

        public Task AbortAsync()
        {
            Aborts++;
            return Task.CompletedTask;
        }
    }

    private static Task<TurnResult<SumResult>> Run(FakeSession session, Func<SumResult, IReadOnlyList<string>>? validate = null) =>
        session.TurnAsync("prompt", Json.Options, TimeSpan.FromSeconds(5), validate ?? (_ => []));

    [Fact]
    public async Task Valid_result_passes_without_corrections()
    {
        var session = new FakeSession(_ => Task.FromResult<object?>(new SumResult(42)));

        var result = await Run(session);

        result.Status.ShouldBe(TurnStatus.Ok);
        result.Value.ShouldBe(new SumResult(42));
        result.Corrections.ShouldBe(0);
        session.Prompts.Count.ShouldBe(1);
    }

    [Fact]
    public async Task Invalid_json_gets_one_correction_in_same_session()
    {
        var session = new FakeSession(
            _ => throw new JsonException("zły token"),
            _ => Task.FromResult<object?>(new SumResult(7)));

        var result = await Run(session);

        result.Status.ShouldBe(TurnStatus.Ok);
        result.Corrections.ShouldBe(1);
        session.Prompts[1].ShouldContain("zły token");
    }

    [Fact]
    public async Task Two_invalid_json_responses_end_with_format_error()
    {
        var session = new FakeSession(_ => throw new JsonException("a"), _ => throw new JsonException("b"));

        var result = await Run(session);

        result.Status.ShouldBe(TurnStatus.FormatError);
        result.Corrections.ShouldBe(1);
    }

    [Fact]
    public async Task Validator_rejection_gets_one_correction_then_validation_error()
    {
        var session = new FakeSession(
            _ => Task.FromResult<object?>(new SumResult(1)),
            _ => Task.FromResult<object?>(new SumResult(2)));

        var result = await Run(session, r => ["suma musi być 3"]);

        result.Status.ShouldBe(TurnStatus.ValidationError);
        result.Errors.ShouldBe(["suma musi być 3"]);
        result.Corrections.ShouldBe(1);
        session.Prompts[1].ShouldContain("suma musi być 3");
    }

    [Fact]
    public async Task Correction_after_validator_rejection_can_succeed()
    {
        var session = new FakeSession(
            _ => Task.FromResult<object?>(new SumResult(1)),
            _ => Task.FromResult<object?>(new SumResult(3)));

        var result = await Run(session, r => r.Sum == 3 ? [] : ["suma musi być 3"]);

        result.Ok.ShouldBeTrue();
        result.Value.ShouldBe(new SumResult(3));
    }

    [Fact]
    public async Task Session_error_is_not_retried_like_invalid_json()
    {
        var session = new FakeSession(_ => throw new InvalidOperationException("Session error: Model \"x\" is not available."));

        var result = await Run(session);

        result.Status.ShouldBe(TurnStatus.SessionError);
        result.Corrections.ShouldBe(0);
        session.Prompts.Count.ShouldBe(1);
    }

    [Fact]
    public async Task Missing_final_structured_response_gets_one_correction()
    {
        var session = new FakeSession(
            _ => throw new InvalidOperationException("The turn completed without a final structured response."),
            _ => Task.FromResult<object?>(new SumResult(5)));

        var result = await Run(session);

        result.Status.ShouldBe(TurnStatus.Ok);
        result.Corrections.ShouldBe(1);
    }

    [Fact]
    public async Task Timeout_aborts_session_and_returns_timeout()
    {
        var session = new FakeSession(_ => throw new TimeoutException());

        var result = await Run(session);

        result.Status.ShouldBe(TurnStatus.Timeout);
        session.Aborts.ShouldBe(1);
    }
}
