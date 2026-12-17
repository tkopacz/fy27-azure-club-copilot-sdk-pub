using System.Text.Json;
using AzureClub.P4.Factory;
using Microsoft.Copilot;
using Microsoft.Extensions.AI;

namespace AzureClub.P4.Factory.Tests;

public sealed class CoordinatorToolsTests
{
    private static readonly string[] FourTools = ["start_worker", "get_worker", "list_workers", "run_gate"];

    private static (WorkerManager Manager, FakeBackend Backend, CoordinatorTools Tools) Setup(Action<FactoryOptions>? configure = null)
    {
        var backend = new FakeBackend();
        var options = new FactoryOptions { MaxWaitSeconds = 1 };
        configure?.Invoke(options);
        var manager = new WorkerManager(backend, options);
        return (manager, backend, new CoordinatorTools(manager));
    }

    private static async Task<JsonElement> InvokeAsync(AIFunction function, params (string Name, object? Value)[] arguments)
    {
        var result = await function.InvokeAsync(new AIFunctionArguments(arguments.ToDictionary(a => a.Name, a => a.Value)));
        var text = result is JsonElement { ValueKind: JsonValueKind.String } je ? je.GetString()! : result?.ToString() ?? "null";
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    [Fact]
    public void Coordinator_allow_list_is_exactly_the_four_app_tools()
    {
        var (manager, _, tools) = Setup();
        using var managerScope = manager;

        var functions = tools.Create();

        functions.Select(f => f.Name).OrderBy(n => n).ShouldBe(FourTools.OrderBy(n => n));
        CoordinatorTools.Names.OrderBy(n => n).ShouldBe(FourTools.OrderBy(n => n));
    }

    [Fact]
    public async Task Start_worker_does_not_hand_out_same_directory_twice()
    {
        var (manager, _, tools) = Setup();
        using var managerScope = manager;
        var start = tools.Create().Single(f => f.Name == "start_worker");

        var first = await InvokeAsync(start, ("usluga", "cart"), ("zadanie", "nagłówki"));
        var second = await InvokeAsync(start, ("usluga", "cart"), ("zadanie", "inne zadanie"));

        first.GetProperty("workerId").GetString().ShouldNotBeNullOrEmpty();
        first.GetProperty("backend").GetString().ShouldBe("falszywy");
        second.GetProperty("ok").GetBoolean().ShouldBeFalse();
        second.GetProperty("kod").GetString().ShouldBe("katalog_zajety");
    }

    [Fact]
    public async Task Start_worker_refuses_service_outside_list()
    {
        var (manager, _, tools) = Setup();
        using var managerScope = manager;

        var result = await InvokeAsync(tools.Create().Single(f => f.Name == "start_worker"), ("usluga", "../etc"), ("zadanie", "x"));

        result.GetProperty("kod").GetString().ShouldBe("nieznana_usluga");
    }

    [Fact]
    public async Task Get_worker_returns_state_last_event_branch_and_files()
    {
        var (manager, backend, tools) = Setup();
        using var managerScope = manager;
        var worker = manager.Start("catalog", "x").Worker!;
        await manager.WaitForStateAsync(worker, WorkerState.Working, TimeSpan.FromSeconds(5));
        worker.SetChangedFiles(["services/catalog/src/Catalog.Api/Program.cs"]);
        worker.Report("edycja Program.cs");
        backend.WorkDone.TrySetResult();

        var result = await InvokeAsync(tools.Create().Single(f => f.Name == "get_worker"), ("workerId", worker.Id));

        result.GetProperty("stan").GetString().ShouldNotBeNullOrEmpty();
        result.GetProperty("ostatnieZdarzenie").GetString().ShouldNotBeNullOrEmpty();
        result.GetProperty("galaz").GetString().ShouldBe($"fabryka/catalog-{worker.Id}");
        result.GetProperty("zmienionePliki")[0].GetString()!.ShouldContain("Program.cs");
        result.TryGetProperty("prUrl", out _).ShouldBeFalse();
    }

    [Fact]
    public async Task Get_worker_with_wait_returns_on_state_change_without_waiting_full_limit()
    {
        var (manager, backend, tools) = Setup(o => o.MaxWaitSeconds = 30);
        using var managerScope = manager;
        var worker = manager.Start("catalog", "x").Worker!;
        await manager.WaitForStateAsync(worker, WorkerState.Working, TimeSpan.FromSeconds(5));
        _ = Task.Run(async () =>
        {
            await Task.Delay(200);
            backend.WorkDone.TrySetResult();
        });

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var result = await InvokeAsync(tools.Create().Single(f => f.Name == "get_worker"), ("workerId", worker.Id), ("czekajSekundy", 25));

        clock.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(10));
        result.GetProperty("stan").GetString().ShouldBe("gotowy");
    }

    [Fact]
    public async Task Get_worker_unknown_id_is_readable_error()
    {
        var (manager, _, tools) = Setup();
        using var managerScope = manager;

        var result = await InvokeAsync(tools.Create().Single(f => f.Name == "get_worker"), ("workerId", "zzzz"));

        result.GetProperty("ok").GetBoolean().ShouldBeFalse();
        result.GetProperty("blad").GetString()!.ShouldContain("list_workers");
    }

    [Fact]
    public async Task List_workers_lists_all_with_states()
    {
        var (manager, _, tools) = Setup();
        using var managerScope = manager;
        manager.Start("catalog", "x");
        manager.Start("cart", "y");

        var result = await InvokeAsync(tools.Create().Single(f => f.Name == "list_workers"));

        result.GetProperty("workerzy").GetArrayLength().ShouldBe(2);
        result.GetProperty("workerzy")[0].GetProperty("usluga").GetString().ShouldBe("catalog");
    }

    [Fact]
    public async Task Run_gate_returns_host_result_not_model_claim()
    {
        var (manager, backend, tools) = Setup();
        using var managerScope = manager;
        backend.Tests = _ => new GateResult(false, "nie przeszło 1");
        var worker = manager.Start("catalog", "x").Worker!;
        backend.WorkDone.TrySetResult();
        await manager.WaitForStateAsync(worker, WorkerState.Ready, TimeSpan.FromSeconds(5));

        var result = await InvokeAsync(tools.Create().Single(f => f.Name == "run_gate"), ("workerId", worker.Id), ("bramka", "testy"));

        result.GetProperty("ok").GetBoolean().ShouldBeFalse();
        result.GetProperty("podsumowanie").GetString()!.ShouldContain("nie przeszło 1");
        result.GetProperty("zadanieZamkniete").GetBoolean().ShouldBeFalse();
        backend.Calls.ShouldContain("testy:catalog");
    }

    [Fact]
    public async Task Run_gate_rejects_unknown_gate()
    {
        var (manager, _, tools) = Setup();
        using var managerScope = manager;
        var worker = manager.Start("catalog", "x").Worker!;

        var result = await InvokeAsync(tools.Create().Single(f => f.Name == "run_gate"), ("workerId", worker.Id), ("bramka", "wdrozenie"));

        result.GetProperty("ok").GetBoolean().ShouldBeFalse();
        result.GetProperty("podsumowanie").GetString()!.ShouldContain("testy");
    }

    [Fact]
    public async Task Coordinator_permissions_allow_only_the_four_app_tools()
    {
        var invocation = new PermissionInvocation();

        foreach (var name in FourTools)
        {
            var decision = await CoordinatorPolicy.OnRequest(PermissionRequests.CustomTool(name), invocation);
            CoordinatorPolicy.Evaluate(PermissionRequests.CustomTool(name)).Allowed.ShouldBeTrue();
            decision.ShouldNotBeNull();
        }

        CoordinatorPolicy.Evaluate(PermissionRequests.CustomTool("bash")).Allowed.ShouldBeFalse();
        CoordinatorPolicy.Evaluate(PermissionRequests.Shell("ls")).Allowed.ShouldBeFalse();
        CoordinatorPolicy.Evaluate(PermissionRequests.Write("x")).Allowed.ShouldBeFalse();
        CoordinatorPolicy.Evaluate(PermissionRequests.Read("x")).Allowed.ShouldBeFalse();
        CoordinatorPolicy.Evaluate(PermissionRequests.Mcp()).Allowed.ShouldBeFalse();
    }

    [Fact]
    public async Task Coordinator_session_options_have_no_file_or_shell_tools()
    {
        var (manager, _, tools) = Setup();
        using var managerScope = manager;
        var appOptions = new AzureClub.Shared.AppOptions();
        appOptions.Model.DataDirectory = AzureClub.Shared.Repo.Out("p4", "test-koordynator");
        await using var factory = new AzureClub.Shared.CopilotFactory(appOptions);

        var options = Coordinator.CreateSessionOptions(factory, tools);

        options.Tools!.AvailableTools.ShouldBe(FourTools, ignoreOrder: true);
        options.Tools.Definitions!.Count.ShouldBe(4);
        options.Cloud.ShouldBeNull();
        options.Permissions!.OnRequest.ShouldNotBeNull();
    }
}
