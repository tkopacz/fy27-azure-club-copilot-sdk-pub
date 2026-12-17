using AzureClub.Credit.Agent;
using AzureClub.Credit.Domain;
using AzureClub.P5.CreditProcess;
using AzureClub.Shared;
using Microsoft.Agents.AI.Workflows;

namespace AzureClub.P5.CreditProcess.Tests;

/// <summary>Fałszywe kroki agentowe (bez modelu): zwracają fakty z dokumentów W-2026-0412 i liczą wywołania.</summary>
public sealed class FakeSteps(bool leaseAndCard = true) : IAgentSteps
{
    public int Analyses;
    public int Appraisals;
    public List<LetterContext> Contracts { get; } = [];
    public List<LetterContext> Letters { get; } = [];

    public Task<AnalysisResult> AnalyzeDocumentsAsync(string applicationId, CancellationToken ct)
    {
        Interlocked.Increment(ref Analyses);
        var liabilities = leaseAndCard
            ? new List<DocumentLiability>
            {
                new(LiabilityKind.LeaseInstallment, "rata leasingu", 1180m, null, new Source("D2", 1, "obciążenie 1 180,00 zł")),
                new(LiabilityKind.CreditCard, "limit karty", null, 8000m, new Source("D4", 1, "Limit karty kredytowej: 8 000,00 zł")),
            }
            : [];
        var analysis = new AnalysisResult(
            applicationId,
            [],
            [
                new DocumentIncome(IncomeKind.EmploymentContract, "wynagrodzenie", 8240.15m, new Source("D1", 2, "8 240,15 zł")),
                new DocumentIncome(IncomeKind.Business, "przychód z działalności", 6000m, new Source("D2", 1, "wpływ 6 000,00 zł")),
            ],
            liabilities,
            []);
        return Task.FromResult(analysis);
    }

    public Task<AppraisalReading> ReadAppraisalAsync(string applicationId, CancellationToken ct)
    {
        Interlocked.Increment(ref Appraisals);
        return Task.FromResult(new AppraisalReading(560_000m, new Source("D5", 3, "Wartość rynkowa lokalu: 560 000 zł")));
    }

    public Task<string> WriteSpecialTermsAsync(LetterContext context, CancellationToken ct)
    {
        Contracts.Add(context);
        return Task.FromResult("Kredyt zabezpiecza hipoteka na nabywanym lokalu.");
    }

    public Task<string> WriteRejectionReasonAsync(LetterContext context, CancellationToken ct)
    {
        Letters.Add(context);
        return Task.FromResult("Wniosek nie spełnia warunków polityki kredytowej.");
    }
}

public sealed class TestEnvironment : IDisposable
{
    public TestEnvironment(bool leaseAndCard = true, decimal? amount = null)
    {
        Root = Path.Combine(Path.GetTempPath(), "p5-testy-" + Guid.NewGuid().ToString("N"));
        var data = Path.Combine(Root, "kredyt");
        CopyDirectory(Repo.Data("kredyt"), data);
        if (amount is { } a)
        {
            var file = Path.Combine(data, "W-2026-0412", "wniosek.json");
            File.WriteAllText(file, File.ReadAllText(file).Replace("420000.00", a.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)));
        }

        Steps = new FakeSteps(leaseAndCard);
        Services = new CreditServices(data, Path.Combine(Root, "zgody.json"), resetConsents: true);
        Store = new ProcessStore(Path.Combine(Root, "out"));
        Context = new ProcessContext(Services, Store, Steps);
    }

    public string Root { get; }

    public FakeSteps Steps { get; }

    public CreditServices Services { get; }

    public ProcessStore Store { get; }

    public ProcessContext Context { get; }

    public Task<InProcessRunResult> RunAsync(Func<ExternalRequest, Task<object>> respond, bool bikConsent = true, CheckpointManager? checkpoints = null) =>
        InProcessRunner.RunAsync(CreditWorkflow.Build(Context), new ApplicationReceived("W-2026-0412", bikConsent), (z, _) => respond(z), checkpoints);

    public void Dispose()
    {
        try { Directory.Delete(Root, true); } catch (IOException) { }
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.GetFiles(source))
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)), true);
        foreach (var directory in Directory.GetDirectories(source))
            CopyDirectory(directory, Path.Combine(target, Path.GetFileName(directory)));
    }
}

public class CreditProcessTests
{
    private static readonly Decision Yes250 = new("W-2026-0412", DecisionKind.YesDifferentAmount, 250_000m, "komitet-1", "Kwota mieści się w limicie DTI.");

    [Fact]
    public async Task Application_outside_policy_goes_to_committee_and_different_amount_decision_yields_contract()
    {
        using var s = new TestEnvironment();

        var run = await s.RunAsync(z => Task.FromResult<object>(z.PortInfo.PortId == Ports.Acceptance
            ? new Acceptance("W-2026-0412", true, "analityk-1")
            : Yes250));

        run.Error.ShouldBeNull();
        run.Requests.ShouldBe([Ports.Committee, Ports.Acceptance]);
        run.Executed.ShouldContain("ProjektUmowy");
        run.Executed.ShouldNotContain("PismoOdmowne");
        run.Result!.Outcome.ShouldBe("umowa-wyslana");

        var history = string.Join("\n", s.Store.ReadHistory("W-2026-0412").Select(w => $"{w.Step}: {w.Description}"));
        history.ShouldContain("LTV 75.0%");
        history.ShouldContain("DTI 51.4%");
        history.ShouldContain("decyduje: komitet");
        history.ShouldContain("ponowny scoring po decyzji: kwota 250");
        history.ShouldContain("DTI 39.5%");
        history.ShouldContain("LTV 44.6%");

        var contract = File.ReadAllText(Path.Combine(s.Store.DirectoryFor("W-2026-0412"), "umowa.md"));
        contract.ShouldContain("Kwota kredytu: 250");
        contract.ShouldContain("Kredyt zabezpiecza hipoteka");
        s.Steps.Contracts.Single().Circumstances.ShouldAllBe(o => !o.Any(char.IsDigit));
    }

    [Fact]
    public async Task Model_steps_run_once_and_process_writes_checkpoints()
    {
        using var s = new TestEnvironment();

        var run = await s.RunAsync(z => Task.FromResult<object>(z.PortInfo.PortId == Ports.Acceptance
            ? new Acceptance("W-2026-0412", true, "analityk-1")
            : Yes250));

        s.Steps.Analyses.ShouldBe(1);
        s.Steps.Appraisals.ShouldBe(1);
        run.Checkpoints.ShouldBeGreaterThan(3);
        run.Executed.ShouldContain("AnalizaDokumentow");
        run.Executed.ShouldContain("Operat");
        run.Executed.ShouldContain("Bik");
    }

    [Fact]
    public async Task Human_decision_is_saved_with_author_time_and_justification()
    {
        using var s = new TestEnvironment();

        await s.RunAsync(z => Task.FromResult<object>(z.PortInfo.PortId == Ports.Acceptance
            ? new Acceptance("W-2026-0412", true, "analityk-1")
            : Yes250));

        var saved = s.Store.ReadDecisions("W-2026-0412").Single();
        saved.Author.ShouldBe("komitet-1");
        saved.Justification.ShouldBe("Kwota mieści się w limicie DTI.");
        saved.Time.ShouldNotBeNull();
        saved.Amount.ShouldBe(250_000m);
    }

    [Fact]
    public async Task Committee_rejection_yields_rejection_letter_with_indicators_from_code()
    {
        using var s = new TestEnvironment();

        var run = await s.RunAsync(z => Task.FromResult<object>(z.PortInfo.PortId == Ports.Acceptance
            ? new Acceptance("W-2026-0412", true, "analityk-1")
            : new Decision("W-2026-0412", DecisionKind.No, null, "komitet-1", "Zbyt wysokie obciążenie.")));

        run.Executed.ShouldContain("PismoOdmowne");
        run.Executed.ShouldNotContain("ProjektUmowy");
        run.Result!.Outcome.ShouldBe("odmowa-wyslana");
        var letter = File.ReadAllText(Path.Combine(s.Store.DirectoryFor("W-2026-0412"), "pismo-odmowne.md"));
        letter.ShouldContain("DTI: 51,4%");
        letter.ShouldContain("Wniosek nie spełnia warunków");
        s.Steps.Letters.Single().Circumstances.ShouldAllBe(o => !o.Any(char.IsDigit));
    }

    [Fact]
    public async Task Application_within_policy_up_to_analyst_limit_goes_to_analyst()
    {
        using var s = new TestEnvironment(leaseAndCard: false, amount: 250_000m);
        var executed = new List<string>();

        var run = await s.RunAsync(z =>
        {
            executed.Add(z.PortInfo.PortId);
            return Task.FromResult<object>(z.PortInfo.PortId == Ports.Acceptance
                ? new Acceptance("W-2026-0412", true, "analityk-1")
                : new Decision("W-2026-0412", DecisionKind.Yes, null, "analityk-1", "W polityce."));
        });

        executed.ShouldBe([Ports.AnalystDecision, Ports.Acceptance]);
        run.Result!.Outcome.ShouldBe("umowa-wyslana");
    }

    [Fact]
    public async Task Different_amount_outside_policy_ends_with_rejection_letter()
    {
        using var s = new TestEnvironment();

        var run = await s.RunAsync(z => Task.FromResult<object>(z.PortInfo.PortId == Ports.Acceptance
            ? new Acceptance("W-2026-0412", true, "analityk-1")
            : new Decision("W-2026-0412", DecisionKind.YesDifferentAmount, 400_000m, "komitet-1", "Obniżenie kwoty.")));

        run.Executed.ShouldContain("PismoOdmowne");
        run.Result!.Outcome.ShouldBe("odmowa-wyslana");
    }

    [Fact]
    public async Task Missing_bik_consent_does_not_fetch_report()
    {
        using var s = new TestEnvironment();

        await s.RunAsync(z => Task.FromResult<object>(z.PortInfo.PortId == Ports.Acceptance
            ? new Acceptance("W-2026-0412", true, "analityk-1")
            : Yes250), bikConsent: false);

        s.Services.Bik.CallCount.ShouldBe(0);
        s.Store.ReadHistory("W-2026-0412").ShouldContain(w => w.Step == "Bik" && w.Description.Contains("brak zgody"));
    }

    [Fact]
    public async Task Rejection_by_approver_does_not_send_document()
    {
        using var s = new TestEnvironment();

        var run = await s.RunAsync(z => Task.FromResult<object>(z.PortInfo.PortId == Ports.Acceptance
            ? new Acceptance("W-2026-0412", false, "analityk-1", "Do poprawy.")
            : Yes250));

        run.Result!.Outcome.ShouldBe("niewyslano");
        File.Exists(Path.Combine(s.Store.DirectoryFor("W-2026-0412"), "umowa.md")).ShouldBeFalse();
    }

    [Fact]
    public void Letter_validator_rejects_digits()
    {
        CopilotSteps.NoDigits(new LetterText("Kwota 100 zł.")).ShouldNotBeEmpty();
        CopilotSteps.NoDigits(new LetterText("Kredyt zabezpiecza hipoteka.")).ShouldBeEmpty();
    }
}
