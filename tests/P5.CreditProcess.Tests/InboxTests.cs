using AzureClub.P5.CreditProcess;
using Microsoft.Extensions.Logging.Abstractions;

namespace AzureClub.P5.CreditProcess.Tests;

public class InboxTests
{
    [Fact]
    public async Task Respond_normalizes_decision_to_workflow_format_and_unblocks_waiter()
    {
        var inbox = new DecisionInbox();
        var request = inbox.Add("W-1", Ports.Committee, "{}");

        inbox.Respond(request.Id, """{"wniosekId":"W-1","rodzaj":"takInnaKwota","kwota":250000,"autor":"k","uzasadnienie":"u"}""").ShouldBeTrue();

        var decision = (Decision)DecisionInbox.Deserialize(Ports.Committee, await request.Response);
        decision.Kind.ShouldBe(DecisionKind.YesDifferentAmount);
        decision.Amount.ShouldBe(250_000m);
        inbox.Pending.ShouldBeEmpty();
        inbox.Respond(request.Id, "{}").ShouldBeFalse();
    }

    [Fact]
    public void Response_with_foreign_application_id_is_rejected()
    {
        var inbox = new DecisionInbox();
        var request = inbox.Add("W-1", Ports.Committee, "{}");

        Should.Throw<System.Text.Json.JsonException>(() =>
            inbox.Respond(request.Id, """{"wniosekId":"..\\x","rodzaj":"nie","autor":"k","uzasadnienie":"u"}"""));
        request.Answered.ShouldBeFalse();
    }

    [Fact]
    public void Reminder_appears_once_after_threshold()
    {
        var root = Path.Combine(Path.GetTempPath(), "p5-przyp-" + Guid.NewGuid().ToString("N"));
        try
        {
            var inbox = new DecisionInbox();
            var store = new ProcessStore(root);
            var start = DateTimeOffset.Now;
            inbox.Add("W-1", Ports.Committee, "{}", start);
            var service = new ReminderService(inbox, store, TimeSpan.FromSeconds(30), NullLogger<ReminderService>.Instance);

            service.Check(start.AddSeconds(29));
            store.ReadReminders("W-1").ShouldBeEmpty();
            service.Check(start.AddSeconds(31));
            service.Check(start.AddSeconds(60));

            store.ReadReminders("W-1").Count.ShouldBe(1);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void Durable_instance_status_yields_pending_ports()
    {
        const string status = """{"pendingEvents":[{"eventName":"Komitet","input":"{\"wniosekId\":\"W-1\"}"}],"events":[],"eventsStartIndex":0}""";

        var pending = DurablePump.ReadPending(status);

        pending.ShouldBe([("Komitet", """{"wniosekId":"W-1"}""")]);
        DurablePump.ReadPending(null).ShouldBeEmpty();
    }
}
