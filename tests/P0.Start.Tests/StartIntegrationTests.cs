using System.Net;
using System.Net.Sockets;
using AzureClub.P0.Start;
using AzureClub.Shared;
using Microsoft.Copilot;

namespace P0.Start.Tests;

/// <summary>Wszystkie scenariusze przykładu 00 z prawdziwym modelem (konto zalogowane w GitHub CLI): <c>dotnet test --filter Category=Integracja</c>.</summary>
[Trait("Category", "Integracja")]
public sealed class StartIntegrationTests
{
    private static readonly string DataDirectory = PrepareDataDirectory();

    private static string PrepareDataDirectory()
    {
        RuntimeEnvironment.PrepareInProcessRuntime();
        var directory = CopilotFactory.DefaultDataDirectory();
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static async Task<string> RunAsync(params string[] cli)
    {
        var output = new StringWriter();
        var code = await StartExample.RunSessionAsync(StartArguments.Parse(cli, null), DataDirectory, output, CancellationToken.None);
        code.ShouldBe(0, output.ToString());
        return output.ToString();
    }

    [Fact]
    public async Task Empty_mode_in_process_calls_the_only_allowed_tool()
    {
        var output = await RunAsync();

        output.ShouldContain($"[narzędzie] {SessionSetup.ClockToolName}");
    }

    [Fact]
    public async Task Empty_mode_in_child_process_calls_the_only_allowed_tool()
    {
        var output = await RunAsync("--runtime", "potomny");

        output.ShouldContain($"[narzędzie] {SessionSetup.ClockToolName}");
    }

    [Fact]
    public async Task Coding_agent_mode_uses_built_in_tools()
    {
        var output = await RunAsync("--tryb", "coding-agent", "Ile plików z rozszerzeniem .dll jest w bieżącym katalogu? Odpowiedz jedną liczbą.");

        output.ShouldContain("[narzędzie]");
        output.ShouldNotContain($"[narzędzie] {SessionSetup.ClockToolName}");
    }

    [Fact]
    public async Task Two_clients_share_one_runtime_server()
    {
        var port = FreePort();
        var server = StartArguments.Parse(["serwer", "--port", port.ToString(), "--token", "test-p0"], null);
        await using var owner = new CopilotClient(ClientSetup.ForServer(server, DataDirectory));
        await owner.StartAsync();

        string[] client = ["--runtime", "serwer", "--port", port.ToString(), "--token", "test-p0"];
        var outputs = await Task.WhenAll(RunAsync(client), RunAsync([.. client, "--tryb", "coding-agent", "Powiedz tylko: OK"]));

        outputs[0].ShouldContain($"[narzędzie] {SessionSetup.ClockToolName}");
        outputs[1].ShouldContain("OK");
    }

    [Fact]
    public async Task Shared_runtime_keeps_conversation_histories_separate_and_resumes_a_session()
    {
        var port = FreePort();
        var server = StartArguments.Parse(["serwer", "--port", port.ToString(), "--token", "test-p0"], null);
        await using var owner = new CopilotClient(ClientSetup.ForServer(server, DataDirectory));
        await owner.StartAsync();

        var output = await RunAsync("--runtime", "serwer", "--port", port.ToString(), "--token", "test-p0", "--demo");
        output.ShouldContain("Historia A zawiera nazwę B: False; historia B zawiera nazwę A: False");
        output.ShouldContain("Wznowiono A:");
        output.ShouldContain("historia zawiera nazwę A: True");
        output.ShouldContain("[A wznowiona] >");
    }

    [Fact]
    public async Task Separate_runtimes_keep_histories_apart_and_b_survives_stopping_a()
    {
        var root = Path.Combine(Path.GetTempPath(), $"p0-runtimes-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var output = new StringWriter();
            var code = await StartExample.RunSessionAsync(StartArguments.Parse(["--demo-osobne"], null), root, output, CancellationToken.None);
            code.ShouldBe(0, output.ToString());
            var text = output.ToString();
            text.ShouldContain("Osobny runtime dla każdej sesji");
            text.ShouldContain("Historia A zawiera nazwę B: False; historia B zawiera nazwę A: False");
            text.ShouldContain("Runtime A zatrzymany");
            text.ShouldContain("[B po zatrzymaniu A]");
            text.ShouldContain("historia zawiera nazwę A: True");
            var run = Directory.GetDirectories(Path.Combine(root, "p0-separate")).ShouldHaveSingleItem();
            Directory.Exists(Path.Combine(run, "A")).ShouldBeTrue();
            Directory.Exists(Path.Combine(run, "B")).ShouldBeTrue();
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
