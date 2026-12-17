using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AzureClub.Credit.Agent;
using AzureClub.Shared;
using Microsoft.Agents.AI.DurableTask;
using Microsoft.Agents.AI.DurableTask.Workflows;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Agents.AI.Workflows.Checkpointing;
using Microsoft.AspNetCore.Builder;
using Microsoft.DurableTask.Client;
using Microsoft.DurableTask.Client.AzureManaged;
using Microsoft.DurableTask.Worker.AzureManaged;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AzureClub.P5.CreditProcess;

public sealed record ProcessCommand(string Command, string ApplicationId, bool InProcess, bool BikConsent, TimeSpan ReminderAfter, string? Url);

/// <summary>Element listy <c>GET /api/skrzynka</c> (klucze JSON bez zmian).</summary>
public sealed record PendingRequestView(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("wniosekId")] string ApplicationId,
    [property: JsonPropertyName("port")] string Port,
    [property: JsonPropertyName("utworzono")] DateTimeOffset Created,
    [property: JsonPropertyName("przypomniano")] bool Reminded,
    [property: JsonPropertyName("tresc")] JsonElement Content);

/// <summary>Host aplikacji: skrzynka decyzji (Razor Pages), proces w pamięci albo na Durable Task (start / worker).</summary>
public static class App
{
    public const string DefaultDts = "Endpoint=http://localhost:8080;TaskHub=default;Authentication=None";

    public static ProcessCommand? Parse(string[] args)
    {
        if (args.Length < 2 || args[0] is not ("start" or "worker"))
            return null;
        var reminderAfter = TimeSpan.FromDays(2);
        string? url = null;
        foreach (var a in args.Skip(2))
        {
            if (a.StartsWith("--przypomnienie=", StringComparison.Ordinal))
                reminderAfter = TimeSpan.FromSeconds(double.Parse(a["--przypomnienie=".Length..], System.Globalization.CultureInfo.InvariantCulture));
            else if (a.StartsWith("--url=", StringComparison.Ordinal))
                url = a["--url=".Length..];
        }
        return new ProcessCommand(args[0], args[1], args.Contains("--inproc"), !args.Contains("--bez-zgody"), reminderAfter, url);
    }

    public static async Task<int> RunAsync(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        var command = Parse(args);
        if (command is null)
        {
            Console.Error.WriteLine("""
                Użycie:
                  dotnet run --project src/P5.CreditProcess -- start  <id wniosku> [--inproc] [--bez-zgody] [--przypomnienie=<sekundy>]
                  dotnet run --project src/P5.CreditProcess -- worker <id wniosku> [--przypomnienie=<sekundy>]
                start  — uruchamia nowy proces (domyślnie na Durable Task; --inproc = w pamięci) i skrzynkę /skrzynka;
                worker — po awarii: wznawia pracę worker'a i podłącza skrzynkę do trwającego procesu (bez ponownego startu).
                """);
            return 2;
        }

        var configuration = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: true)
            .AddEnvironmentVariables()
            .Build();
        var options = AppOptions.Load(configuration);
        var dts = configuration["DURABLE_TASK_SCHEDULER_CONNECTION_STRING"] ?? DefaultDts;
        var outputDirectory = Repo.Out("p5");
        Directory.CreateDirectory(outputDirectory);

        var services = new CreditServices(Repo.Data("kredyt"), Path.Combine(outputDirectory, "zgody.json"), resetConsents: command.Command == "start");
        var store = new ProcessStore(outputDirectory);
        using var audit = new Audit(Path.Combine(outputDirectory, "audyt.jsonl"));
        using var telemetry = Telemetry.Start(options.Telemetry);
        await using var factory = new CopilotFactory(options);
        var context = new ProcessContext(services, store, new CopilotSteps(factory, services, store, audit));
        var workflow = CreditWorkflow.Build(context);
        var inbox = new DecisionInbox();

        var builder = WebApplication.CreateBuilder();
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Logging.AddFilter("AzureClub", LogLevel.Information);
        builder.WebHost.UseUrls(command.Url ?? configuration["Skrzynka:Url"] ?? "http://localhost:5300");
        builder.Services.AddSingleton(inbox);
        builder.Services.AddSingleton(store);
        builder.Services.AddRazorPages();
        builder.Services.AddHostedService(sp => new ReminderService(inbox, store, command.ReminderAfter, sp.GetRequiredService<ILogger<ReminderService>>()));

        if (command.InProcess)
        {
            builder.Services.AddHostedService(sp => new InProcessProcessService(workflow, command, inbox, store, sp.GetRequiredService<IHostApplicationLifetime>()));
        }
        else
        {
            builder.Services.ConfigureDurableWorkflows(
                o => o.AddWorkflow(workflow),
                workerBuilder: b => b.UseDurableTaskScheduler(dts),
                clientBuilder: b => b.UseDurableTaskScheduler(dts));
            builder.Services.AddHostedService(sp => new DurablePump(workflow, command, inbox, store,
                sp.GetRequiredService<DurableTaskClient>(), sp.GetRequiredService<IWorkflowClient>(), sp.GetRequiredService<IHostApplicationLifetime>(),
                sp.GetRequiredService<ILogger<DurablePump>>()));
        }

        var app = builder.Build();
        app.MapGet("/", () => Results.Redirect("/skrzynka"));
        app.MapRazorPages();
        app.MapGet("/api/skrzynka", (DecisionInbox s) => s.Pending.Select(p => new PendingRequestView(p.Id, p.ApplicationId, p.Port, p.Created, p.Reminded, JsonDocument.Parse(p.ContentJson).RootElement)));
        app.MapPost("/api/skrzynka/{id}", async (string id, HttpRequest request, DecisionInbox s) =>
        {
            // Wymóg application/json wymusza preflight CORS i blokuje wysyłkę z obcych stron (CSRF).
            if (request.ContentType?.StartsWith("application/json", StringComparison.OrdinalIgnoreCase) != true)
                return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
            using var reader = new StreamReader(request.Body);
            var body = await reader.ReadToEndAsync();
            try
            {
                return s.Respond(id, body) ? Results.Accepted() : Results.NotFound();
            }
            catch (JsonException ex)
            {
                return Results.BadRequest(ex.Message);
            }
        });

        Console.WriteLine($"Skrzynka decyzji: {string.Join(", ", app.Urls.DefaultIfEmpty(command.Url ?? "http://localhost:5300"))}/skrzynka");
        await app.RunAsync();
        return 0;
    }

    internal static string ResultSummary(ProcessResult w) =>
        $"Wynik procesu {w.ApplicationId}: {w.Outcome}" + (w.GrantedAmount is null ? "" : $", kwota {w.GrantedAmount}") + $" → {w.OutputDirectory}";
}

/// <summary>Uruchamia proces w pamięci (checkpointy w <c>out/p5/&lt;wniosek&gt;/checkpointy</c>); odpowiedzi na RequestPort przychodzą ze skrzynki.</summary>
public sealed class InProcessProcessService(Workflow workflow, ProcessCommand command, DecisionInbox inbox, ProcessStore store, IHostApplicationLifetime lifetime) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await Task.Yield();
        try
        {
            var directory = Directory.CreateDirectory(Path.Combine(store.DirectoryFor(command.ApplicationId), "checkpointy"));
            using var checkpointStore = new FileSystemJsonCheckpointStore(directory);
            var checkpoints = CheckpointManager.CreateJson(checkpointStore, new JsonSerializerOptions());
            var run = await InProcessRunner.RunAsync(workflow, new ApplicationReceived(command.ApplicationId, command.BikConsent),
                async (request, token) =>
                {
                    var port = request.PortInfo.PortId;
                    var item = inbox.Add(command.ApplicationId, port, RequestContent(request));
                    Console.WriteLine($"Oczekuję na decyzję: {item.Id}");
                    return DecisionInbox.Deserialize(port, await item.Response.WaitAsync(token));
                }, checkpoints, null, ct);
            Console.WriteLine(run.Result is { } w ? App.ResultSummary(w) : $"Proces zakończony bez wyniku: {run.Error}");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
        }
        finally
        {
            lifetime.StopApplication();
        }
    }

    private static string RequestContent(ExternalRequest request) =>
        request.TryGetDataAs<CreditAssessment>(out var assessment) ? JsonSerializer.Serialize(assessment, DecisionInbox.ReadOptions)
        : request.TryGetDataAs<Document>(out var document) ? JsonSerializer.Serialize(document, DecisionInbox.ReadOptions)
        : request.Data.ToString() ?? "";
}

/// <summary>
/// Most między skrzynką a instancją orkiestracji Durable Task: wznawia (start) albo podłącza się do trwającego procesu (worker),
/// odczytuje oczekujące prośby ze statusu instancji i odsyła odpowiedzi zdarzeniem zewnętrznym o nazwie RequestPort.
/// </summary>
public sealed class DurablePump(Workflow workflow, ProcessCommand command, DecisionInbox inbox, ProcessStore store,
    DurableTaskClient client, IWorkflowClient workflowClient, IHostApplicationLifetime lifetime, ILogger<DurablePump> logger) : BackgroundService
{
    public static string InstanceId(string applicationId) => $"kredyt-{applicationId}";

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await Task.Yield();
        var id = InstanceId(command.ApplicationId);
        var tracked = new HashSet<string>();
        try
        {
            var existing = await client.GetInstanceAsync(id, false, ct);
            if (command.Command == "start")
            {
                if (existing is { IsRunning: true })
                    throw new InvalidOperationException($"Instancja {id} już trwa — użyj polecenia 'worker'.");
                if (existing is not null)
                    await client.PurgeInstanceAsync(id, cancellation: ct);
                store.History(command.ApplicationId, "Start", $"Durable Task, instancja {id}");
                await workflowClient.StreamAsync(workflow, new ApplicationReceived(command.ApplicationId, command.BikConsent), id, ct);
                Console.WriteLine($"Uruchomiono instancję {id}.");
            }
            else
            {
                if (existing is null)
                    throw new InvalidOperationException($"Brak instancji {id}.");
                Console.WriteLine($"Podłączono do instancji {id} ({existing.RuntimeStatus}).");
            }

            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
            while (await timer.WaitForNextTickAsync(ct))
            {
                var meta = await client.GetInstanceAsync(id, true, ct);
                if (meta is null)
                    continue;
                if (meta.RuntimeStatus is Microsoft.DurableTask.Client.OrchestrationRuntimeStatus.Completed)
                {
                    var result = store.Load<ProcessResult>(command.ApplicationId, "wynik.json");
                    Console.WriteLine(result is null ? "Proces zakończony (brak wynik.json)." : App.ResultSummary(result));
                    break;
                }
                if (meta.RuntimeStatus is Microsoft.DurableTask.Client.OrchestrationRuntimeStatus.Failed or Microsoft.DurableTask.Client.OrchestrationRuntimeStatus.Terminated)
                {
                    Console.Error.WriteLine($"Proces {meta.RuntimeStatus}: {meta.FailureDetails?.ErrorMessage}");
                    break;
                }
                var pending = ReadPending(meta.SerializedCustomStatus);
                foreach (var (port, content) in pending)
                {
                    var key = $"{port}-{command.ApplicationId}";
                    if (!tracked.Add(key))
                        continue;
                    var request = inbox.Add(command.ApplicationId, port, content);
                    Console.WriteLine($"Oczekuję na decyzję: {request.Id}");
                    _ = SendBackAsync(id, request, ct);
                }
                tracked.IntersectWith(pending.Select(o => $"{o.Port}-{command.ApplicationId}"));
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
        }
        finally
        {
            lifetime.StopApplication();
        }
    }

    private async Task SendBackAsync(string instance, InboxRequest request, CancellationToken ct)
    {
        try
        {
            var json = await request.Response.WaitAsync(ct);
            await client.RaiseEventAsync(instance, request.Port, json, ct);
            store.History(request.ApplicationId, "Skrzynka", $"Odpowiedź na {request.Port} wysłana do instancji");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Nie udało się odesłać odpowiedzi na {Id}", request.Id);
        }
    }

    internal static IReadOnlyList<(string Port, string Content)> ReadPending(string? status)
    {
        if (string.IsNullOrWhiteSpace(status))
            return [];
        try
        {
            using var document = JsonDocument.Parse(status);
            if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("pendingEvents", out var list))
                return [];
            return list.EnumerateArray()
                .Select(e => (e.GetProperty("eventName").GetString()!, e.GetProperty("input").GetString() ?? ""))
                .ToList();
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
