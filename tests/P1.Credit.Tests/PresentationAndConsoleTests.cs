using AzureClub.Credit.Agent;
using Spectre.Console;

namespace AzureClub.P1.Credit.Tests;

public class ResultPresenterTests
{
    [Fact]
    public void Show_displays_facts_with_quotes_scoring_and_analyst_decision()
    {
        var console = new TestConsole();

        ResultPresenter.Show(console, SampleRecommendations.AfterBik(), turnNumber: 2);

        var text = console.Output;
        text.ShouldContain("tura 2");
        text.ShouldContain("8 240,15 zł");
        text.ShouldContain("D1, str. 2");
        text.ShouldContain(SampleRecommendations.QuoteD1);
        text.ShouldContain("51,4%");
        text.ShouldContain("39,5%");
        text.ShouldContain("250 000,00 zł");
        text.ShouldContain("Kwota do 250 000 zł");
        text.ShouldContain("Decyzja: analityk");
    }

    [Fact]
    public void Pln_and_Percent_use_polish_formats()
    {
        ResultPresenter.Pln(3_022.27m).Replace('\u00A0', ' ').ShouldBe("3 022,27 zł");
        ResultPresenter.Percent(64.5m).ShouldBe("64,5%");
    }

    [Fact]
    public void Square_brackets_in_quote_do_not_break_markup()
    {
        var recommendation = SampleRecommendations.AfterBik() with
        {
            Facts = [new("inne", "Opis [x]", null, new("D2", 1, "cytat [z nawiasami]"))],
        };
        var console = new TestConsole();

        ResultPresenter.Show(console, recommendation, 1);

        console.Output.ShouldContain("cytat [z nawiasami]");
    }

    [Fact]
    public void Preview_describes_hook_denial_call_and_persona_completion()
    {
        var denial = new AuditEntry(DateTimeOffset.UtcNow, AuditEntryKind.Hook, "dokumenty", "bik_report", Decision: "deny", Reason: "brak zgody klienta na BIK");
        var call = new AuditEntry(DateTimeOffset.UtcNow, AuditEntryKind.Hook, null, "credit_score", Decision: "allow");
        var persona = new AuditEntry(DateTimeOffset.UtcNow, AuditEntryKind.Persona, "polityka");
        var host = new AuditEntry(DateTimeOffset.UtcNow, AuditEntryKind.Host, Decision: "tura.start");

        LivePreview.Describe(denial)!.ShouldContain("odmowa hooka: brak zgody klienta na BIK");
        LivePreview.Describe(call)!.ShouldContain("koordynator: credit_score");
        LivePreview.Describe(persona)!.ShouldContain("persona polityka zakończyła pracę");
        LivePreview.Describe(host).ShouldBeNull();
    }

    [Fact]
    public void Live_preview_prints_audit_entries_until_disposed()
    {
        var console = new TestConsole();
        using var audit = new Audit();

        using (new LivePreview(console, new object(), audit))
            audit.Hook("dokumenty", "bik_report", "1", "{}", "deny", "brak zgody");
        audit.Hook("dokumenty", "read_doc", "2", "{}", "allow");

        console.Output.ShouldContain("bik_report");
        console.Output.ShouldNotContain("read_doc");
    }
}

public class AnalystConsoleTests
{
    private static readonly AnalystQuestion Question = new(
        "Czy uwzględnić dochód z działalności gospodarczej?", ["uwzględnić 50%", "nie uwzględniać"]);

    [Fact]
    public async Task Analyst_selects_option_with_arrows_and_enter()
    {
        var console = new TestConsole(ansi: true);
        console.Keys.Down().Enter();
        var analyst = new AnalystConsole(console, new object());

        var answer = await analyst.AnswerAsync(Question, CancellationToken.None);

        answer.ShouldBe("nie uwzględniać");
        console.Output.ShouldContain("Czy uwzględnić dochód z działalności gospodarczej?");
        console.Output.ShouldContain("Odpowiedź analityka: nie uwzględniać");
    }

    [Fact]
    public async Task First_option_is_default()
    {
        var console = new TestConsole(ansi: true);
        console.Keys.Enter();

        var answer = await new AnalystConsole(console, new object()).AnswerAsync(Question, CancellationToken.None);

        answer.ShouldBe("uwzględnić 50%");
    }

    [Fact]
    public async Task Question_without_options_is_text_field()
    {
        var console = new TestConsole();
        console.Keys.Text("tak").Enter();

        var answer = await new AnalystConsole(console, new object())
            .AnswerAsync(new AnalystQuestion("Komentarz?", []), CancellationToken.None);

        answer.ShouldBe("tak");
    }

    [Fact]
    public async Task Cancellation_interrupts_waiting_for_analyst_answer()
    {
        var console = new TestConsole(ansi: true);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));

        await Should.ThrowAsync<OperationCanceledException>(() =>
            new AnalystConsole(console, new object()).AnswerAsync(Question, cancellation.Token));
    }

    [Fact]
    public async Task Auto_analyst_answers_constantly_and_shows_it_in_console()
    {
        var console = new TestConsole(interactive: false);
        var analyst = new AutoAnalystConsole(console, new object(), "uwzględnić 50%");

        var answer = await analyst.AnswerAsync(Question, CancellationToken.None);

        answer.ShouldBe("uwzględnić 50%");
        console.Output.ShouldContain("Odpowiedź analityka (automatyczna): uwzględnić 50%");
    }
}
