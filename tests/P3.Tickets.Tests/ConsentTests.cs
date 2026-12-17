using System.Text.Json;
using AzureClub.Tickets.Sessions;
using Microsoft.Copilot;
using Microsoft.Copilot.Rpc;

namespace P3.Tickets.Tests;

public class ConsentBrokerTests
{
    private static readonly JsonElement Arguments = JsonDocument.Parse("""{"orderId":4711,"powod":"paczka uszkodzona"}""").RootElement.Clone();

    [Fact]
    public async Task User_consent_unblocks_pending_request()
    {
        var broker = new ConsentBroker(TimeSpan.FromSeconds(30));
        ConsentRequest? submitted = null;

        var pending = broker.RequestAsync("sesja-1", "create_return", "Zwrot zamówienia 4711", Arguments, p => submitted = p, CancellationToken.None);
        submitted.ShouldNotBeNull();
        broker.Pending("sesja-1").Single().Id.ShouldBe(submitted.Id);

        broker.Resolve("sesja-1", submitted.Id, granted: true).ShouldBeTrue();

        (await pending).ShouldBe(ConsentDecision.Granted);
        broker.Pending("sesja-1").ShouldBeEmpty();
    }

    [Fact]
    public async Task User_refusal_ends_request_with_denial()
    {
        var broker = new ConsentBroker(TimeSpan.FromSeconds(30));
        ConsentRequest? submitted = null;

        var pending = broker.RequestAsync("sesja-1", "create_return", "Zwrot", Arguments, p => submitted = p, CancellationToken.None);
        broker.Resolve("sesja-1", submitted!.Id, granted: false);

        (await pending).ShouldBe(ConsentDecision.Denied);
    }

    [Fact]
    public async Task No_decision_within_timeout_means_denial()
    {
        var broker = new ConsentBroker(TimeSpan.FromMilliseconds(150));

        var decision = await broker.RequestAsync("sesja-1", "create_return", "Zwrot", Arguments, null, CancellationToken.None);

        decision.ShouldBe(ConsentDecision.NoDecision);
        broker.Pending("sesja-1").ShouldBeEmpty();
    }

    [Fact]
    public async Task Decision_for_another_session_or_unknown_request_is_ignored()
    {
        var broker = new ConsentBroker(TimeSpan.FromMilliseconds(300));
        ConsentRequest? submitted = null;
        var pending = broker.RequestAsync("sesja-anny", "create_return", "Zwrot", Arguments, p => submitted = p, CancellationToken.None);

        broker.Resolve("sesja-piotra", submitted!.Id, granted: true).ShouldBeFalse();
        broker.Resolve("sesja-anny", "nie-ma-takiej", granted: true).ShouldBeFalse();

        (await pending).ShouldBe(ConsentDecision.NoDecision);
    }

    [Fact]
    public async Task Cancelling_session_ends_wait_with_denial()
    {
        var broker = new ConsentBroker(TimeSpan.FromSeconds(30));
        using var cts = new CancellationTokenSource();

        var pending = broker.RequestAsync("sesja-1", "create_return", "Zwrot", Arguments, null, cts.Token);
        await cts.CancelAsync();

        (await pending).ShouldBe(ConsentDecision.Denied);
        broker.Pending("sesja-1").ShouldBeEmpty();
    }
}

public class PermissionPolicyTests
{
    private static PermissionRequestCustomTool ToolName(string name) => new()
    {
        ToolName = name,
        ToolDescription = "test",
        Args = JsonDocument.Parse("""{"orderId":4711,"powod":"paczka uszkodzona"}""").RootElement.Clone(),
    };

    private static (Func<PermissionRequest, PermissionInvocation, Task<PermissionDecision>> Policy, ConsentBroker Broker, List<ConsentRequest> Requests) Create(TimeSpan timeout)
    {
        var broker = new ConsentBroker(timeout);
        var requests = new List<ConsentRequest>();
        return (PermissionPolicy.For("sesja-1", broker, requests.Add), broker, requests);
    }

    [Fact]
    public async Task Create_return_without_user_decision_is_not_approved()
    {
        var (policy, _, requests) = Create(TimeSpan.FromMilliseconds(150));

        var decision = await policy(ToolName("create_return"), new PermissionInvocation());

        decision.ShouldBeOfType<PermissionDecisionReject>();
        requests.Count.ShouldBe(1);
        requests[0].ToolName.ShouldBe("create_return");
    }

    [Fact]
    public async Task Create_return_after_user_consent_is_approved_once()
    {
        var (policy, broker, requests) = Create(TimeSpan.FromSeconds(30));

        var pending = policy(ToolName("create_return"), new PermissionInvocation());
        broker.Resolve("sesja-1", requests.Single().Id, granted: true);

        (await pending).ShouldBeOfType<PermissionDecisionApproveOnce>();
    }

    [Fact]
    public async Task Create_return_after_user_refusal_is_rejected()
    {
        var (policy, broker, requests) = Create(TimeSpan.FromSeconds(30));

        var pending = policy(ToolName("create_return"), new PermissionInvocation());
        broker.Resolve("sesja-1", requests.Single().Id, granted: false);

        (await pending).ShouldBeOfType<PermissionDecisionReject>();
    }

    [Theory]
    [InlineData("inne_narzedzie")]
    [InlineData("add_note")]
    public async Task Other_custom_tools_are_rejected_without_asking_user(string name)
    {
        var (policy, _, requests) = Create(TimeSpan.FromSeconds(30));

        (await policy(ToolName(name), new PermissionInvocation())).ShouldBeOfType<PermissionDecisionReject>();
        requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task Other_permission_kinds_are_denied_by_default()
    {
        var (policy, _, requests) = Create(TimeSpan.FromSeconds(30));

        (await policy(new PermissionRequest(), new PermissionInvocation())).ShouldBeOfType<PermissionDecisionReject>();
        requests.ShouldBeEmpty();
    }
}
