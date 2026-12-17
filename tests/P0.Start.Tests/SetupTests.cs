using AzureClub.P0.Start;
using Microsoft.Copilot;
using Microsoft.Copilot.Rpc;

namespace P0.Start.Tests;

public sealed class SetupTests
{
    private const string DataDirectory = @"C:\dane-runtime";

    [Fact]
    public void In_process_runtime_loads_runtime_into_this_process()
    {
        var options = ClientSetup.ForRun(StartArguments.Parse([], null), DataDirectory);

        options.Mode.ShouldBe(CopilotClientMode.Empty);
        options.Runtime.ShouldBeOfType<InProcessRuntimeConnection>().BaseDirectory.ShouldBe(DataDirectory);
    }

    [Fact]
    public void Child_process_runtime_spawns_bundled_runtime_over_stdio()
    {
        var options = ClientSetup.ForRun(StartArguments.Parse(["--tryb", "coding-agent", "--runtime", "potomny"], null), DataDirectory);

        options.Mode.ShouldBe(CopilotClientMode.CodingAgent);
        var runtime = options.Runtime.ShouldBeOfType<SpawnedStdioRuntimeConnection>();
        runtime.Path.ShouldBeNull();
        runtime.BaseDirectory.ShouldBe(DataDirectory);
    }

    [Fact]
    public void Shared_server_client_connects_over_tcp_without_owning_the_runtime()
    {
        var options = ClientSetup.ForRun(StartArguments.Parse(["--runtime", "serwer", "--port", "4500", "--token", "sekret"], null), DataDirectory);

        var runtime = options.Runtime.ShouldBeOfType<TcpRuntimeConnection>();
        runtime.Host.ShouldBe("127.0.0.1");
        runtime.Port.ShouldBe(4500);
        runtime.ConnectionToken.ShouldBe("sekret");
    }

    [Fact]
    public void Server_spawns_runtime_listening_on_tcp_with_token()
    {
        var options = ClientSetup.ForServer(StartArguments.Parse(["serwer", "--port", "4500", "--token", "sekret"], null), DataDirectory);

        var runtime = options.Runtime.ShouldBeOfType<SpawnedTcpRuntimeConnection>();
        runtime.Port.ShouldBe(4500);
        runtime.ConnectionToken.ShouldBe("sekret");
        runtime.BaseDirectory.ShouldBe(DataDirectory);
    }

    [Fact]
    public void Empty_session_exposes_only_the_example_tool()
    {
        var options = SessionSetup.Create(StartArguments.Parse([], null));

        options.EnableConfigDiscovery.ShouldBe(false);
        options.Tools!.AvailableTools.ShouldBe([SessionSetup.ClockToolName]);
        options.Tools.Definitions!.Select(d => d.Name).ShouldBe([SessionSetup.ClockToolName]);
    }

    [Fact]
    public void Coding_agent_session_keeps_built_in_tools()
    {
        var options = SessionSetup.Create(StartArguments.Parse(["--tryb", "coding-agent"], null));

        (options.Tools?.AvailableTools ?? []).ShouldBeEmpty();
        (options.Tools?.Definitions ?? []).ShouldBeEmpty();
        options.Permissions!.OnRequest.ShouldNotBeNull();
    }

    [Fact]
    public void Read_only_policy_approves_reads_and_rejects_everything_else()
    {
        ReadOnlyPolicy.Decide(new PermissionRequestRead { Path = "README.md", Intention = "test" }).ShouldBeOfType<PermissionDecisionApproveOnce>();
        ReadOnlyPolicy.Decide(new PermissionRequestWrite { FileName = "README.md", CanOfferSessionApproval = false, Diff = "", Intention = "test" })
            .ShouldBeOfType<PermissionDecisionReject>();
        ReadOnlyPolicy.Decide(new PermissionRequestShell
        {
            FullCommandText = "rm -rf .", CanOfferSessionApproval = false, Commands = [], HasWriteFileRedirection = false,
            Intention = "test", PossiblePaths = [], PossibleUrls = [],
        }).ShouldBeOfType<PermissionDecisionReject>();
    }
}
