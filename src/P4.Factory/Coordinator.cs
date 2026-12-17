using System.Text;
using AzureClub.Shared;
using Microsoft.Copilot;
using Microsoft.Copilot.Rpc;

namespace AzureClub.P4.Factory;

/// <summary>
/// Koordynator: sesja <c>Empty</c> w procesie hosta z czterema narzędziami aplikacji. Model planuje i rozdziela zadania,
/// ale o stanie zadań rozstrzyga <see cref="WorkerManager"/>: host dopinguje model, dopóki workerzy nie są zamknięci.
/// </summary>
public sealed class Coordinator(CopilotFactory factory, WorkerManager manager, string? promptsDirectory = null)
{
    public const int MaxNudges = 4;

    public static CreateSessionOptions CreateSessionOptions(CopilotFactory factory, CoordinatorTools tools, string? promptsDirectory = null)
    {
        var system = SystemPrompt.Customize(
            Prompts.Load("koordynator", promptsDirectory),
            Prompts.Load("koordynator-zasady", promptsDirectory));
        var options = factory.SessionOptions(tools.Create(), system, CoordinatorPolicy.OnRequest);
        options.Execution ??= new SessionExecutionOptions();
        options.Execution.MaxToolTurns = 200;
        return options;
    }

    public string OrderPrompt(string order)
    {
        var text = new StringBuilder();
        text.AppendLine("Zlecenie:");
        text.AppendLine(order);
        text.AppendLine();
        text.AppendLine($"Usługi (osobne katalogi services/<usługa>): {string.Join(", ", manager.Options.Services)}.");
        text.AppendLine($"Backend workerów: {manager.BackendName}.");
        text.AppendLine("Wynik: workerzy uruchomieni dla każdej usługi, bramki testy i recenzja wykonane dla każdego, zadania zamknięte przez host.");
        return text.ToString();
    }

    /// <summary>Prowadzi zlecenie do końca; zwraca ostatnią odpowiedź koordynatora (stan zadań pozostaje w <see cref="WorkerManager"/>).</summary>
    public async Task<string> ExecuteAsync(string order, TimeSpan limit, Action<string>? logLine = null, CancellationToken ct = default)
    {
        var tools = new CoordinatorTools(manager);
        await using var session = await factory.Client.CreateSessionAsync(CreateSessionOptions(factory, tools, promptsDirectory), ct);
        using var log = SessionEventLog.Attach(session, Repo.Out("p4", "koordynator"));
        log.ToolCompleted += w => logLine?.Invoke($"koordynator → {w.ToolName}: {Truncate(w.Arguments)} ⇒ {Truncate(w.Result)}");

        var prompt = OrderPrompt(order);
        var response = "";
        using var clock = CancellationTokenSource.CreateLinkedTokenSource(ct);
        clock.CancelAfter(limit);

        for (var nudge = 0; ; nudge++)
        {
            var result = await session.SendAndWaitAsync(new MessageOptions { Prompt = prompt }, Timeout.InfiniteTimeSpan, clock.Token);
            response = result?.Data?.Content ?? response;

            var comments = Unfinished(manager);
            if (comments is null || nudge >= MaxNudges)
                break;
            logLine?.Invoke($"host dopinguje koordynatora ({nudge + 1}/{MaxNudges}): {comments.ReplaceLineEndings(" ")}");
            prompt = comments;
        }
        return response;
    }

    /// <summary>Komunikat dla modelu, gdy zadania nie są zamknięte przez bramki hosta; null, gdy wszystko skończone.</summary>
    public static string? Unfinished(WorkerManager manager)
    {
        var workers = manager.Workers;
        if (workers.Count == 0)
            return "Nie uruchomiono żadnego workera. Zadanie nie jest wykonane: uruchom workerów (start_worker), po jednym na usługę.";

        var open = workers.Where(w => w.IsActive).ToList();
        if (open.Count == 0)
            return null;

        var description = new StringBuilder("Zadania nie są zamknięte przez bramki hosta. Deklaracja „testy przechodzą” niczego nie zamyka. Stan:\n");
        foreach (var worker in open)
        {
            var next = worker.State switch
            {
                WorkerState.Ready when worker.TestsOk != true => "uruchom run_gate(testy)",
                WorkerState.Ready when worker.ReviewOk != true => "uruchom run_gate(recenzja)",
                _ => "poczekaj na koniec pracy (get_worker z czekajSekundy)",
            };
            description.AppendLine($"- {worker.Id} ({worker.Service}): {worker.State.Label()}; następny krok: {next}");
        }
        return description.ToString();
    }

    private static string Truncate(string? text) =>
        string.IsNullOrEmpty(text) ? "" : text.Length <= 160 ? text : text[..160] + "…";
}
