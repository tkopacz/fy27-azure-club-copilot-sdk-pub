using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using AzureClub.Shared;
using Microsoft.Copilot;
using Microsoft.Copilot.Rpc;

namespace AzureClub.P4.Factory;

/// <summary>
/// Backend kontenerowy: każdy worker to kontener <c>w-&lt;id&gt;</c> w sieci <c>fabryka-net</c> (bez wyjścia na świat, tylko proxy z allow-listą)
/// z runtime Copilot w trybie serwera TCP. Host łączy się przez kontener-przekaźnik na porcie z puli, prowadzi sesję workera
/// (piaskownica, polityka zgód, ustawienia zarządzane, budżet, nadzór ciszy) i sam wykonuje bramki. Tryb offline: wynik to łatka w <c>out/</c>.
/// </summary>
public sealed class ContainerBackend : IWorkerBackend, IAsyncDisposable
{
    private static readonly TimeSpan ShortTimeout = TimeSpan.FromSeconds(60);

    private readonly IPodman _podman;
    private readonly FactoryNetwork _network;
    private readonly FactoryOptions _options;
    private readonly AppOptions _appOptions;
    private readonly string _seedBundle;
    private readonly string _promptsDirectory;
    private readonly string _outDirectory;
    private readonly Func<CancellationToken, Task<string>> _gitHubToken;
    private readonly Action<string>? _log;
    private readonly PortPool _ports;
    private readonly ConcurrentDictionary<string, WorkerContext> _contexts = new();
    private readonly SemaphoreSlim _tokenLock = new(1, 1);
    private string? _token;

    public ContainerBackend(IPodman podman, FactoryNetwork network, FactoryOptions options, AppOptions appOptions, string seedBundle,
        string promptsDirectory, string outDirectory, Func<CancellationToken, Task<string>>? gitHubToken = null, Action<string>? log = null)
    {
        _podman = podman;
        _network = network;
        _options = options;
        _appOptions = appOptions;
        _seedBundle = seedBundle;
        _promptsDirectory = promptsDirectory;
        _outDirectory = outDirectory;
        _gitHubToken = gitHubToken ?? GitHubToken.GetAsync;
        _log = log;
        _ports = new PortPool(options.PortFrom, options.PortTo);
    }

    public string Name => "kontener";

    public async Task RunAsync(Worker worker, CancellationToken ct)
    {
        await _network.EnsureAsync(ct);
        worker.Report($"sieć {_options.Network} i proxy z allow-listą gotowe");

        var context = new WorkerContext(worker, _ports.Acquire(), Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant());
        _contexts[worker.Id] = context;
        Masking.Register(context.ConnectionToken);
        var gitHubToken = await GetTokenAsync(ct);
        var name = ContainerArguments.WorkerName(worker.Id);

        await Require(ContainerArguments.Create(_options, worker, _network.ProxyAddress), ShortTimeout, ct,
            ContainerArguments.SecretEnvironment(context.ConnectionToken, gitHubToken));
        await Require(["cp", _seedBundle, $"{name}:/seed/repo.bundle"], ShortTimeout, ct);
        await Require(["start", name], ShortTimeout, ct);
        worker.Report($"kontener {name} wystartowany; klonowanie repozytorium demonstracyjnego i start runtime");
        await Require(ContainerArguments.Relay(_options, worker, context.Port), ShortTimeout, ct);
        await WaitForRuntimeAsync(worker, name, ct);

        var probe = await NetworkProbe.RunAsync(_podman, name, ct);
        worker.Report($"sonda sieci (host): {probe.Description}");
        if (!probe.Ok)
            throw new InvalidOperationException($"sonda sieci nie przeszła: {probe.Description}");

        context.Client = new CopilotClient(new CopilotClientOptions
        {
            Mode = CopilotClientMode.CodingAgent,
            Runtime = RuntimeConnection.ForTcp("127.0.0.1", context.Port, context.ConnectionToken),
        });
        await context.Client.StartAsync(ct);
        context.Session = await context.Client.CreateSessionAsync(WorkerSessionOptions(worker, context), ct);
        context.EventLog = SessionEventLog.Attach(context.Session, Path.Combine(_outDirectory, "zdarzenia"));
        context.EventLog.EventReceived += evt => HandleEvent(worker, context, evt);
        worker.Report($"sesja workera {context.Session.SessionId[..8]}: piaskownica, polityka zgód i ustawienia zarządzane aktywne");

        await TurnAsync(worker, context, $"Wykonaj zadanie w usłudze „{worker.Service}”:\n{worker.Assignment}", ct);
    }

    public async Task ReviseAsync(Worker worker, string comments, CancellationToken ct)
    {
        var context = GetContext(worker);
        await TurnAsync(worker, context, comments, ct);
    }

    public Task<GateResult> RunTestsAsync(Worker worker, CancellationToken ct) =>
        ContainerGates.RunTestsAsync(_podman, worker, ct);

    public async Task<GateResult> ReviewAsync(Worker worker, CancellationToken ct)
    {
        var context = GetContext(worker);
        var diff = await ContainerGates.DiffAsync(_podman, worker, _options.MaxDiffChars, ct);
        return await ReviewerSdk.ReviewAsync(context.Client!, _appOptions, worker, diff, _promptsDirectory,
            Path.Combine(_outDirectory, "zdarzenia"), ReviewerSdk.ReadOnlyTools, WorkerPolicy.RepoRoot, ct);
    }

    public async Task<string?> CreatePatchAsync(Worker worker, CancellationToken ct) =>
        await ContainerGates.PatchAsync(_podman, worker, _outDirectory, ct);

    public async Task StopAsync(Worker worker)
    {
        if (!_contexts.TryRemove(worker.Id, out var context))
            return;

        context.EventLog?.Dispose();
        try
        {
            if (context.Session is not null)
                await context.Session.DisposeAsync();
            if (context.Client is not null)
                await context.Client.DisposeAsync();
        }
        catch (Exception e)
        {
            _log?.Invoke($"zamykanie sesji {worker.Id}: {e.Message}");
        }

        await _podman.RunAsync(["rm", "-f", ContainerArguments.WorkerName(worker.Id), ContainerArguments.RelayName(worker.Id)], ShortTimeout);
        _ports.Release(context.Port);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var context in _contexts.Values)
            await StopAsync(context.Worker);
        _tokenLock.Dispose();
    }

    private WorkerContext GetContext(Worker worker) =>
        _contexts.TryGetValue(worker.Id, out var context) && context.Session is not null
            ? context
            : throw new InvalidOperationException($"worker {worker.Id} nie ma aktywnej sesji");

    private async Task<string> GetTokenAsync(CancellationToken ct)
    {
        await _tokenLock.WaitAsync(ct);
        try
        {
            if (_token is null)
            {
                _token = await _gitHubToken(ct);
                Masking.Register(_token);
            }
            return _token;
        }
        finally
        {
            _tokenLock.Release();
        }
    }

    private async Task<CommandResult> Require(IReadOnlyList<string> arguments, TimeSpan limit, CancellationToken ct,
        IReadOnlyDictionary<string, string?>? environment = null)
    {
        var result = await _podman.RunAsync(arguments, limit, ct, environment);
        return result.Ok
            ? result
            : throw new InvalidOperationException($"podman {string.Join(' ', arguments.Take(3))} zakończył się kodem {result.ExitCode}: {Masking.Mask(result.Combined)}");
    }

    private async Task WaitForRuntimeAsync(Worker worker, string name, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromMinutes(3));
        try
        {
            while (true)
            {
                var logs = await _podman.RunAsync(["logs", name], ShortTimeout, limit.Token);
                if (logs.Combined.Contains("listening on port", StringComparison.OrdinalIgnoreCase))
                {
                    worker.Report("runtime Copilot w kontenerze nasłuchuje (tryb serwera TCP)");
                    return;
                }
                var state = await _podman.RunAsync(["inspect", "--format", "{{.State.Running}}", name], ShortTimeout, limit.Token);
                if (!state.Output.Trim().Equals("true", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"kontener {name} zakończył działanie przed startem runtime: {Masking.Mask(logs.Combined)}");
                await Task.Delay(TimeSpan.FromSeconds(1), limit.Token);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new InvalidOperationException($"runtime Copilot w kontenerze {name} nie zaczął nasłuchiwać w ciągu 3 minut");
        }
    }

    private CreateSessionOptions WorkerSessionOptions(Worker worker, WorkerContext context)
    {
        var policy = new WorkerPolicy(worker.Service, refusal => worker.Report(Masking.Mask(Truncate(refusal, 200))));
        var options = new CreateSessionOptions
        {
            Model = _appOptions.Model.Name,
            WorkingDirectory = WorkerPolicy.RepoRoot,
            EnableConfigDiscovery = false,
            SystemMessage = SystemPrompt.Customize(
                Fill(Prompts.Load("worker", _promptsDirectory), worker),
                Fill(Prompts.Load("worker-zasady", _promptsDirectory), worker)),
            Permissions = new SessionPermissionOptions
            {
                OnRequest = policy.OnRequest,
                Sandbox = policy.CreateSandbox(_network.ProxyAddress),
            },
            Policy = new SessionPolicyOptions { ManagedSettings = WorkerPolicy.CreateManagedSettings() },
        };
        if (_options.WorkerBudgetAiCredits is { } budget)
            options.Execution = new SessionExecutionOptions { Limits = new SessionLimitsConfig { MaxAiCredits = budget } };
        return options;
    }

    private static string Fill(string template, Worker worker) => template.Replace("{{usluga}}", worker.Service, StringComparison.Ordinal);

    private async Task TurnAsync(Worker worker, WorkerContext context, string prompt, CancellationToken ct)
    {
        worker.SetState(WorkerState.Working, "tura workera rozpoczęta");
        worker.Touch();
        using var turnEnd = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var supervisor = Supervisor.WatchAsync(worker, () => context.Session!.AbortAsync(CancellationToken.None),
            _options.NoEventsTimeout, _options.SupervisionPeriod, TimeProvider.System, turnEnd.Token);
        try
        {
            var response = await context.Session!.SendAndWaitAsync(prompt, _options.WorkerTurnLimit, ct);
            var text = response?.Data?.Content?.ReplaceLineEndings(" ");
            if (!string.IsNullOrWhiteSpace(text))
                worker.Report($"worker (deklaracja, nie wynik bramki): {Truncate(text, 160)}");
        }
        catch (TimeoutException)
        {
            worker.SetState(WorkerState.Suspended, $"przekroczono limit tury ({_options.WorkerTurnLimit.TotalMinutes:0} min) — przerwanie sesji");
            await context.Session!.AbortAsync(CancellationToken.None);
        }
        catch (Exception) when (worker.State == WorkerState.Suspended)
        {
            // tura przerwana przez nadzór (AbortAsync); stan zawieszony jest już zapisany
        }
        finally
        {
            await turnEnd.CancelAsync();
            await supervisor;
        }

        if (worker.State == WorkerState.Suspended)
            return;
        await RefreshChangesAsync(worker, ct);
    }

    private async Task RefreshChangesAsync(Worker worker, CancellationToken ct)
    {
        var status = await _podman.RunAsync(
            ContainerArguments.Exec(ContainerArguments.WorkerName(worker.Id), WorkerPolicy.RepoRoot, "git", "status", "--porcelain", "-uall"), ShortTimeout, ct);
        if (status.Ok)
            worker.SetChangedFiles(ContainerGates.ChangedFiles(status.Output));
    }

    private void HandleEvent(Worker worker, WorkerContext context, SessionEvent evt)
    {
        worker.Touch();
        var description = evt switch
        {
            ToolExecutionStartEvent start => $"narzędzie {start.Data.ToolName}: {Truncate(DescribeArguments(start.Data.Arguments), 90)}",
            ToolExecutionCompleteEvent { Data.Success: false } end => $"narzędzie nie powiodło się: {Truncate(end.Data.Error?.Message ?? "błąd", 140)}",
            SandboxDecisionEvent decision => $"piaskownica: {decision.Data.Kind}",
            SessionErrorEvent error => $"błąd sesji: {Truncate(error.Data.Message, 140)}",
            _ => null,
        };
        if (description is not null)
            worker.Report(Masking.Mask(description));

        if (evt is SessionLimitsExhaustedRequestedEvent budget)
            _ = HandleBudgetExhaustedAsync(worker, context, budget);
    }

    private static async Task HandleBudgetExhaustedAsync(Worker worker, WorkerContext context, SessionLimitsExhaustedRequestedEvent evt)
    {
        worker.Report($"budżet kosztu wyczerpany ({evt.Data.UsedAiCredits:0.##}/{evt.Data.MaxAiCredits:0.##} AI Credits) — host odmawia dopłaty");
        try
        {
            await context.Session!.Rpc.Ui.HandlePendingSessionLimitsExhaustedAsync(evt.Data.RequestId,
                new UISessionLimitsExhaustedResponse { Action = UISessionLimitsExhaustedResponseAction.Cancel });
        }
        catch (Exception e)
        {
            worker.Report($"nie udało się odmówić dopłaty: {e.Message}");
        }
    }

    private static string DescribeArguments(JsonElement? arguments)
    {
        if (arguments is not { ValueKind: JsonValueKind.Object } item)
            return "";
        if (item.TryGetProperty("command", out var command) && command.ValueKind == JsonValueKind.String)
            return command.GetString()!.ReplaceLineEndings(" ");
        foreach (var key in new[] { "path", "file", "pattern" })
        {
            if (item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String)
                return value.GetString()!;
        }
        return item.GetRawText();
    }

    private static string Truncate(string text, int max) => text.Length <= max ? text : text[..max] + "…";

    private sealed class WorkerContext(Worker worker, int port, string connectionToken)
    {
        public Worker Worker { get; } = worker;

        public int Port { get; } = port;

        public string ConnectionToken { get; } = connectionToken;

        public CopilotClient? Client { get; set; }

        public CopilotSession? Session { get; set; }

        public SessionEventLog? EventLog { get; set; }
    }
}
