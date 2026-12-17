using AzureClub.Credit.Agent;
using AzureClub.Credit.Domain;
using AzureClub.Shared;

namespace AzureClub.P1.Credit.Tests;

public sealed class ConsoleRunTests : IDisposable
{
    private const string Id = SampleRecommendations.Id;
    private readonly string _directory = Repo.Out("testy", "p1-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly TestConsole _console = new();
    private readonly Audit _audit = new();

    public ConsoleRunTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        _audit.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    private CustomerConsents ConsentsWithoutConsent()
    {
        var file = Path.Combine(_directory, "zgody.json");
        File.WriteAllText(file, $$"""{ "{{Id}}": { "bik": false } }""");
        return new CustomerConsents(file);
    }

    private ConsoleRun CreateRun(FakeEvaluationSession session, CustomerConsents consents, params string[] commands) =>
        new(session, consents, _audit, _console, new CommandScript(commands), Id, _directory);

    [Fact]
    public async Task Consent_completes_evaluation_in_same_session_and_saves_recommendation()
    {
        var consents = ConsentsWithoutConsent();
        var session = new FakeEvaluationSession(FakeEvaluationSession.Succeeded(SampleRecommendations.Preliminary()), FakeEvaluationSession.Succeeded(SampleRecommendations.AfterBik()));
        var run = CreateRun(session, consents, $"zgoda {Id}");

        var code = await run.RunAsync(CancellationToken.None);

        code.ShouldBe(ExitCode.Ok);
        session.Commands.ShouldBe(["ocena", ConsoleRun.CommandAfterConsent]);
        consents.HasBikConsent(Id).ShouldBeTrue();
        _audit.Entries.ShouldContain(e => e.Kind == AuditEntryKind.Host && e.Decision == "zgoda.zarejestrowana");
        _console.Output.ShouldContain("Tura 2");

        var saved = ResultStore.Load(run.RecommendationFile)!;
        saved.RequestedScoring.Dti.ShouldBe(51.4m);
        saved.AlternativeScoring!.Amount.ShouldBe(250_000m);
        saved.Facts[0].Source.Quote.ShouldBe(SampleRecommendations.QuoteD1);
        saved.DecisionBelongsTo.ShouldBe("analityk");
    }

    [Fact]
    public async Task Consent_for_other_application_is_rejected_and_command_prompt_returns()
    {
        var consents = ConsentsWithoutConsent();
        var session = new FakeEvaluationSession(FakeEvaluationSession.Succeeded(SampleRecommendations.Preliminary()), FakeEvaluationSession.Succeeded(SampleRecommendations.AfterBik()));

        var code = await CreateRun(session, consents, "zgoda W-2026-9999", "pomoc", "zatwierdź", $"zgoda {Id}").RunAsync(CancellationToken.None);

        code.ShouldBe(ExitCode.Ok);
        _console.Output.ShouldContain("wymaga numeru bieżącego wniosku");
        _console.Output.ShouldContain("Nieznane polecenie");
        session.Commands.Count.ShouldBe(2);
        consents.HasBikConsent(Id).ShouldBeTrue();
    }

    [Theory]
    [InlineData("koniec")]
    [InlineData(null)]
    public async Task Exit_or_no_commands_leaves_preliminary_evaluation_without_consent(string? command)
    {
        var consents = ConsentsWithoutConsent();
        var session = new FakeEvaluationSession(FakeEvaluationSession.Succeeded(SampleRecommendations.Preliminary()));

        var code = await CreateRun(session, consents, command is null ? Array.Empty<string>() : [command]).RunAsync(CancellationToken.None);

        code.ShouldBe(ExitCode.Ok);
        consents.HasBikConsent(Id).ShouldBeFalse();
        session.Commands.ShouldBe(["ocena"]);
        ResultStore.Load(Path.Combine(_directory, "rekomendacja.json"))!.RequestedScoring.Dti.ShouldBe(43.0m);
    }

    [Fact]
    public async Task Recommendation_rejected_by_validator_means_manual_review_and_no_result_file()
    {
        var consents = ConsentsWithoutConsent();
        var invalid = TurnResult<Recommendation>.RejectedByValidator(null, ["cytat nie występuje na stronie D1:2"], TimeSpan.FromSeconds(1), 1);
        var session = new FakeEvaluationSession(invalid);

        var code = await CreateRun(session, consents, $"zgoda {Id}").RunAsync(CancellationToken.None);

        code.ShouldBe(ExitCode.ManualReview);
        _console.Output.ShouldContain("Tura 1: BladWalidacji — do ręcznej analizy");
        _console.Output.ShouldContain("cytat nie występuje na stronie D1:2");
        File.Exists(Path.Combine(_directory, "rekomendacja.json")).ShouldBeFalse();
        consents.HasBikConsent(Id).ShouldBeFalse();
        _audit.Entries.ShouldContain(e => e.Decision == "do-recznej-analizy" && e.Content == "tura 1: BladWalidacji");
    }

    [Fact]
    public async Task Second_turn_failure_keeps_preliminary_evaluation_and_returns_manual_review_code()
    {
        var consents = ConsentsWithoutConsent();
        var session = new FakeEvaluationSession(
            FakeEvaluationSession.Succeeded(SampleRecommendations.Preliminary()),
            TurnResult<Recommendation>.TimedOut(TimeSpan.FromSeconds(120), 0));

        var code = await CreateRun(session, consents, $"zgoda {Id}").RunAsync(CancellationToken.None);

        code.ShouldBe(ExitCode.ManualReview);
        ResultStore.Load(Path.Combine(_directory, "rekomendacja.json"))!.RequestedScoring.Dti.ShouldBe(43.0m);
    }
}
