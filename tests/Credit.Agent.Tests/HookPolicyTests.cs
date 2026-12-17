using System.Text.Json;
using AzureClub.Shared;

namespace AzureClub.Credit.Agent.Tests;

public class HookPolicyTests
{
    private const string Id = TestSession.Id;

    private static HookPolicy Hooks(CreditAgent.Mode mode, bool consent, out Audit audit)
    {
        var session = new TestSession(bikConsent: consent);
        audit = new Audit();
        return new HookPolicy(mode, Id, session.Services.Consents, audit);
    }

    private static JsonElement Arguments(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [Fact]
    public void BikReport_without_consent_is_denied_with_reason_and_allowed_after_consent()
    {
        var withoutConsent = Hooks(CreditAgent.Mode.Console, consent: false, out _);
        var withConsent = Hooks(CreditAgent.Mode.Console, consent: true, out _);

        var denial = withoutConsent.Evaluate(null, "bik_report");

        denial.Allow.ShouldBeFalse();
        denial.Reason.ShouldBe(HookPolicy.NoConsentReason);
        withConsent.Evaluate(null, "bik_report").Allow.ShouldBeTrue();
    }

    [Fact]
    public void Consent_registered_during_session_changes_hook_decision()
    {
        var session = new TestSession();
        var hooks = new HookPolicy(CreditAgent.Mode.Console, Id, session.Services.Consents, new Audit());

        hooks.Evaluate(null, "bik_report").Allow.ShouldBeFalse();
        session.Services.Consents.RegisterBik(Id);
        hooks.Evaluate(null, "bik_report").Allow.ShouldBeTrue();
    }

    [Fact]
    public void Documents_persona_has_only_list_docs_and_read_doc_without_credit_score_and_bik_report()
    {
        var hooks = Hooks(CreditAgent.Mode.Console, consent: true, out _);

        hooks.Evaluate("dokumenty", "list_docs").Allow.ShouldBeTrue();
        hooks.Evaluate("dokumenty", "read_doc").Allow.ShouldBeTrue();
        hooks.Evaluate("dokumenty", "credit_score").Allow.ShouldBeFalse();
        hooks.Evaluate("dokumenty", "bik_report").Allow.ShouldBeFalse();
        hooks.Evaluate("polityka", "credit_score").Allow.ShouldBeTrue();
        hooks.Evaluate("polityka", "read_doc").Allow.ShouldBeFalse();
        AgentScope.PersonaTools("dokumenty").ShouldNotContain("credit_score");
        AgentScope.PersonaTools("dokumenty").ShouldNotContain("bik_report");
    }

    [Fact]
    public void Coordinator_does_not_read_documents_or_compute_scoring_itself()
    {
        var hooks = Hooks(CreditAgent.Mode.Console, consent: true, out _);

        hooks.Evaluate(null, "read_doc").Allow.ShouldBeFalse();
        hooks.Evaluate(null, "credit_score").Allow.ShouldBeFalse();
        hooks.Evaluate(null, "rejestr_zgod").Allow.ShouldBeTrue();
        hooks.Evaluate(null, "ask_user").Allow.ShouldBeTrue();
        hooks.Evaluate(null, "powershell").Allow.ShouldBeFalse();
    }

    [Fact]
    public void Analysis_mode_denies_bik_report_credit_score_ask_user_and_policy_persona()
    {
        var hooks = Hooks(CreditAgent.Mode.Analysis, consent: true, out _);

        hooks.Evaluate(null, "bik_report").Allow.ShouldBeFalse();
        hooks.Evaluate(null, "credit_score").Allow.ShouldBeFalse();
        hooks.Evaluate(null, "ask_user").Allow.ShouldBeFalse();
        hooks.Evaluate(null, "task", Arguments("""{"agent_type":"polityka"}""")).Allow.ShouldBeFalse();
        hooks.Evaluate(null, "task", Arguments("""{"agent_type":"dokumenty"}""")).Allow.ShouldBeTrue();
        hooks.Evaluate("dokumenty", "credit_score").Allow.ShouldBeFalse();
        AgentScope.OwnTools(CreditAgent.Mode.Analysis).ShouldBe(["list_docs", "read_doc"]);
    }

    [Fact]
    public void Task_delegation_requires_known_persona()
    {
        var hooks = Hooks(CreditAgent.Mode.Console, consent: false, out _);

        hooks.Evaluate(null, "task", Arguments("""{"agent_type":"dokumenty","prompt":"x"}""")).Allow.ShouldBeTrue();
        hooks.Evaluate(null, "task", Arguments("""{"agent_type":"general-purpose","prompt":"x"}""")).Allow.ShouldBeFalse();
        hooks.Evaluate(null, "task", Arguments("""{"prompt":"x"}""")).Allow.ShouldBeFalse();
    }
}

public class CreditServicesTests
{
    private static string NewDirectory() => Repo.Out("testy", Guid.NewGuid().ToString("N")[..8]);

    [Fact]
    public void Consents_start_without_consent_and_saved_consent_survives_reload()
    {
        var file = Path.Combine(NewDirectory(), "zgody.json");
        var consents = CustomerConsents.WithReset(Path.Combine(Repo.Data("kredyt"), "zgody.json"), file);

        consents.HasBikConsent("W-2026-0412").ShouldBeFalse();
        consents.RegisterBik("W-2026-0412", new DateTimeOffset(2026, 9, 14, 10, 0, 0, TimeSpan.Zero));

        var again = new CustomerConsents(file).Read("W-2026-0412");
        again.Bik.ShouldBeTrue();
        again.ConsentDate.ShouldBe(new DateTimeOffset(2026, 9, 14, 10, 0, 0, TimeSpan.Zero));
        new CustomerConsents(file).HasBikConsent("W-0000-0000").ShouldBeFalse();
    }

    [Fact]
    public void Consent_reset_restores_no_consent_state()
    {
        var file = Path.Combine(NewDirectory(), "zgody.json");
        var pattern = Path.Combine(Repo.Data("kredyt"), "zgody.json");
        CustomerConsents.WithReset(pattern, file).RegisterBik("W-2026-0412");

        CustomerConsents.WithReset(pattern, file).HasBikConsent("W-2026-0412").ShouldBeFalse();
    }

    [Fact]
    public void BIK_service_counts_calls_and_returns_entries_from_bik_json()
    {
        var bik = new BikService(Path.Combine(Repo.Data("kredyt"), "bik.json"));

        bik.CallCount.ShouldBe(0);
        var report = bik.Report("W-2026-0412");

        bik.CallCount.ShouldBe(1);
        report.ShouldContain(p => p.Institution == "Bank B" && p.Limit == 15_000m);
        report.ShouldContain(p => p.Institution == "Bank C" && p.Installment == 420m);
        bik.Report("W-0000-0000").ShouldBeEmpty();
        bik.CallCount.ShouldBe(2);
    }

    [Fact]
    public void Analyst_decisions_for_application_give_50_percent_share_and_answers_are_normalized()
    {
        var decisions = AnalystDecisions.Load(Repo.Data("kredyt"), "W-2026-0412");

        decisions.Answer(QuestionCodes.BusinessUnder12M).ShouldBe("uwzględnić 50%");
        decisions.BusinessShare().ShouldBe(0.5m);
        AnalystDecisions.BusinessShare("Nie\u00A0uwzględniać").ShouldBe(0m);
        AnalystDecisions.BusinessShare("UWZGLĘDNIĆ 50%").ShouldBe(0.5m);
        AnalystDecisions.BusinessShare("może").ShouldBeNull();
        AnalystDecisions.Load(Repo.Data("kredyt"), "W-0000-0000").BusinessShare().ShouldBeNull();
    }

    [Fact]
    public void Skill_polityka_kredytowa_describes_all_question_codes_and_fact_kinds()
    {
        var skill = File.ReadAllText(Repo.Skills("polityka-kredytowa", "SKILL.md"));

        skill.ShouldStartWith("---");
        skill.ShouldContain("name: polityka-kredytowa");
        foreach (var code in QuestionCodes.All) skill.ShouldContain(code);
        foreach (var kind in new[]
                 {
                     FactKind.ContractIncome, FactKind.BusinessRevenue, FactKind.BusinessStartDate,
                     FactKind.LeaseInstallment, FactKind.LoanInstallment, FactKind.CardLimit,
                })
            skill.ShouldContain(kind);
        skill.ShouldContain(QuestionCodes.AnswerInclude50);
        skill.ShouldContain(QuestionCodes.AnswerExclude);
    }

    [Fact]
    public void Prompts_have_coordinator_sections_and_personas_do_not_require_out_of_scope_tools()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "prompts");
        var sections = PromptSections.Split(Prompts.Load("koordynator", directory));

        sections.Keys.ShouldBe(["Tożsamość", "Zasady wspólne", "Konsola", "Analiza"], ignoreOrder: true);
        sections["Analiza"].ShouldContain("DZIALALNOSC_PONIZEJ_12M");
        Prompts.Load("dokumenty", directory).ShouldNotContain("`credit_score` (");
        Prompts.Load("polityka", directory).ShouldContain("credit_score");
    }
}

public class AuditTests
{
    [Fact]
    public void Audit_writes_JSONL_with_argument_hash_without_their_content()
    {
        var file = Path.Combine(Repo.Out("testy", Guid.NewGuid().ToString("N")[..8]), "audyt.jsonl");
        using (var audit = new Audit(file))
        {
            audit.Hook("dokumenty", "read_doc", "call-1", """{"docId":"D1","strona":2}""", "allow");
            audit.Hook(null, "bik_report", "call-2", "{}", "deny", HookPolicy.NoConsentReason);
            audit.Tool("dokumenty", "read_doc", "call-1", """{"docId":"D1","strona":2}""", "wynik", success: true);
            audit.AnalystAnswer("Czy uwzględnić 50%?", "uwzględnić 50%");
            audit.Entries.Count.ShouldBe(4);
        }

        var lines = File.ReadAllLines(file);
        lines.Length.ShouldBe(4);
        lines[0].ShouldNotContain("docId");
        lines[0].ShouldContain(Audit.Sha256("""{"docId":"D1","strona":2}"""));
        lines[1].ShouldContain("Brak zarejestrowanej zgody klienta");
        Audit.Sha256("a").ShouldBe(Audit.Sha256("a"));
        Audit.Sha256("a").ShouldNotBe(Audit.Sha256("b"));
    }

    [Fact]
    public void Written_event_delivers_entries_and_subscriber_error_does_not_lose_entry()
    {
        using var audit = new Audit();
        var received = new List<string>();
        audit.Written += w => received.Add(w.Decision ?? "");
        audit.Written += _ => throw new InvalidOperationException("błąd podglądu");

        audit.Host("zgoda.zarejestrowana");
        audit.Hook(null, "bik_report", "1", "{}", "deny", "brak zgody");

        received.ShouldBe(["zgoda.zarejestrowana", "deny"]);
        audit.Entries.Count.ShouldBe(2);
    }
}
