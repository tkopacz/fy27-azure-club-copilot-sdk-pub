using System.Diagnostics;
using System.Text;
using AzureClub.Shared;
using Microsoft.Extensions.Configuration;
using Spectre.Console;

namespace AzureClub.P4.Factory;

/// <summary>Spina fabrykę: konfiguracja, telemetria, backend workerów, koordynator i widok. Kody wyjścia: 0 wszystko zamknięte, 1 przebieg niepełny, 2 błąd użycia/konfiguracji, 3 brak środowiska.</summary>
public static class App
{
    public static async Task<int> RunAsync(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);

        FactoryArguments arguments;
        try
        {
            arguments = FactoryArguments.Parse(args);
        }
        catch (FormatException e)
        {
            Console.Error.WriteLine($"Błąd: {e.Message}");
            Console.Error.WriteLine(FactoryArguments.Usage);
            return 2;
        }
        if (arguments.Help)
        {
            Console.WriteLine(FactoryArguments.Usage);
            return 0;
        }

        var configuration = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: false)
            .AddEnvironmentVariables("AZURECLUB_")
            .Build();
        var appOptions = AppOptions.Load(configuration);
        var options = configuration.GetSection(FactoryOptions.SectionName).Get<FactoryOptions>() ?? new FactoryOptions();

        if (arguments.Services is { Count: > 0 } selected)
        {
            var unknown = selected.Except(options.Services).ToList();
            if (unknown.Count > 0)
            {
                Console.Error.WriteLine($"Błąd: nieznane usługi: {string.Join(", ", unknown)}; dozwolone: {string.Join(", ", options.Services)}");
                return 2;
            }
            options.Services = [.. selected];
        }

        using var cancellation = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cancellation.Cancel();
        };

        if (arguments.Command == FactoryArguments.CleanupCommand)
            return await CleanupAsync(options, cancellation.Token);

        string order;
        try
        {
            order = arguments.OrderText;
        }
        catch (FormatException e)
        {
            Console.Error.WriteLine($"Błąd: {e.Message}");
            return 2;
        }

        return await RunFactoryAsync(arguments, order, appOptions, options, cancellation);
    }

    private static async Task<int> RunFactoryAsync(FactoryArguments arguments, string order, AppOptions appOptions, FactoryOptions options,
        CancellationTokenSource cancellation)
    {
        var ct = cancellation.Token;
        var promptsDirectory = Path.Combine(AppContext.BaseDirectory, "prompts");
        var interactive = !arguments.NoLiveView && !LiveView.IsOutputRedirected;
        WorkerManager? manager = null;
        var view = new LiveView(AnsiConsole.Console, Console.Out, interactive, () => manager?.Workers ?? []);

        Console.WriteLine($"Fabryka poprawek — backend: {arguments.Backend}; usługi: {string.Join(", ", options.Services)}");
        Console.WriteLine($"Zlecenie: {order}");

        using var telemetry = Telemetry.Start(appOptions.Telemetry);
        using var root = Telemetry.Source.StartActivity("fabryka poprawek", ActivityKind.Internal);
        root?.SetTag("fabryka.backend", arguments.Backend);
        root?.SetTag("fabryka.uslugi", string.Join(",", options.Services));

        IWorkerBackend backend;
        await using var factory = new CopilotFactory(appOptions);
        try
        {
            var result = arguments.Backend == "chmura"
                ? await PrepareCloudAsync(arguments, appOptions, options, factory, promptsDirectory, view, ct)
                : await PrepareContainerAsync(appOptions, options, promptsDirectory, ct);
            if (result.Error is not null)
            {
                Console.Error.WriteLine($"Błąd: {result.Error}");
                return 3;
            }
            backend = result.Backend!;
        }
        catch (FormatException e)
        {
            Console.Error.WriteLine($"Błąd: {e.Message}");
            return 2;
        }

        manager = new WorkerManager(backend, options, traceParent: root?.Context ?? default);
        var coordinator = new Coordinator(factory, manager, promptsDirectory);
        var limit = TimeSpan.FromMinutes(arguments.TimeLimitMinutes ?? 60);

        var exitCode = 0;
        try
        {
            var response = await view.RunAsync(() => coordinator.ExecuteAsync(order, limit, view.Log, ct));
            Console.WriteLine();
            Console.WriteLine($"Odpowiedź koordynatora: {response.ReplaceLineEndings(" ")}");
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine(ct.IsCancellationRequested ? "Przerwano (Ctrl+C)." : $"Przekroczono limit przebiegu ({limit.TotalMinutes:0} min).");
            exitCode = 1;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"Błąd koordynatora: {Masking.Mask(e.Message)}");
            exitCode = 1;
        }
        finally
        {
            await manager.StopAllAsync();
            manager.Dispose();
            if (backend is IAsyncDisposable disposable)
                await disposable.DisposeAsync();
        }

        Console.WriteLine();
        view.ShowSummary();
        if (root is not null)
            Console.WriteLine($"Ślad OpenTelemetry: trace_id {root.TraceId} (koordynator i workerzy w jednym śladzie)");
        if (arguments.Backend == "kontener")
            Console.WriteLine("Siec fabryka-net i proxy zostają do kolejnego przebiegu; usuwa je: dotnet run --project src/P4.Factory -- sprzatnij");

        var all = manager.Workers;
        var allClosed = all.Count > 0 && all.All(w => w.State == WorkerState.Closed);
        return exitCode == 0 && allClosed ? 0 : 1;
    }

    private sealed record PreparedBackend(IWorkerBackend? Backend, string? Error);

    private static async Task<PreparedBackend> PrepareContainerAsync(AppOptions appOptions, FactoryOptions options, string promptsDirectory, CancellationToken ct)
    {
        var podman = new PodmanCli();
        var info = await podman.RunAsync(["info", "--format", "{{.Version.Version}}"], TimeSpan.FromSeconds(60), ct);
        if (!info.Ok)
            return new PreparedBackend(null, $"podman nie odpowiada (backend kontenerowy go wymaga; docker nie jest używany). Uruchom maszynę: podman machine start. Szczegóły: {info.Combined}");

        string token;
        try
        {
            token = await GitHubToken.GetAsync(ct);
        }
        catch (InvalidOperationException e)
        {
            return new PreparedBackend(null, e.Message);
        }
        Masking.Register(token);

        Console.WriteLine("Przygotowanie repozytorium demonstracyjnego (git bundle z dane/repo-sklep)…");
        var seed = await SeedRepo.CreateAsync(Repo.Data("repo-sklep"), Repo.Out("p4", "seed"), ct);
        Console.WriteLine($"Repozytorium demonstracyjne: commit {seed.Commit[..8]}");

        var network = new FactoryNetwork(podman, options, Path.Combine(Repo.Root, "src", "P4.Worker"), Path.Combine(Repo.Root, "infra", "p4", "proxy"));
        var backend = new ContainerBackend(podman, network, options, appOptions, seed.Bundle, promptsDirectory, Repo.Out(),
            _ => Task.FromResult(token));
        return new PreparedBackend(backend, null);
    }

    private static async Task<PreparedBackend> PrepareCloudAsync(FactoryArguments arguments, AppOptions appOptions, FactoryOptions options,
        CopilotFactory factory, string promptsDirectory, LiveView view, CancellationToken ct)
    {
        var repo = CloudRepository.Parse(arguments.Repo ?? options.CloudRepository, arguments.Branch ?? options.CloudBranch);
        var github = new GitHubCli(maxDiffChars: options.MaxDiffChars);
        var preflight = await github.PreflightAsync(repo, ct);
        if (!preflight.Ok)
            return new PreparedBackend(null, preflight.Message);

        var eventsDirectory = Repo.Out("p4", "zdarzenia");
        var sessionFactory = new SdkCloudSessionFactory(factory.Client, appOptions, options.WorkerTurnLimit, eventsDirectory);
        Task<GateResult> Reviewer(Worker worker, string diff) =>
            ReviewerSdk.ReviewAsync(factory.Client, appOptions, worker, diff, promptsDirectory, eventsDirectory, [], null, ct);
        return new PreparedBackend(new CloudBackend(sessionFactory, github, repo, Reviewer, new CloudOptions(), view.Log), null);
    }

    private static async Task<int> CleanupAsync(FactoryOptions options, CancellationToken ct)
    {
        var network = new FactoryNetwork(new PodmanCli(), options, "", "");
        await network.CleanupAllAsync(ct);
        Console.WriteLine($"Usunięto kontenery workerów, proxy {options.ProxyContainer} i sieć {options.Network} (brakujące obiekty są pomijane).");
        return 0;
    }
}
