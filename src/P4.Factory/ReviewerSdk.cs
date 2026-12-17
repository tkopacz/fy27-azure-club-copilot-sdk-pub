using AzureClub.Shared;
using Microsoft.Copilot;

namespace AzureClub.P4.Factory;

/// <summary>
/// Recenzent jako custom agent <c>recenzent-bezpieczenstwa</c> w osobnej, krótkiej sesji: tylko odczyt (view, grep albo wcale),
/// bez zapisu i bez shella; wynik to werdykt JSON walidowany schematem.
/// </summary>
public static class ReviewerSdk
{
    public const string AgentName = "recenzent-bezpieczenstwa";
    public static readonly IReadOnlyList<string> ReadOnlyTools = ["view", "grep"];

    public static CreateSessionOptions CreateSessionOptions(AppOptions appOptions, Worker worker, string promptsDirectory,
        IReadOnlyList<string> tools, string? workingDirectory)
    {
        var options = new CreateSessionOptions
        {
            Model = appOptions.Model.Name,
            EnableConfigDiscovery = false,
            Tools = new SessionToolOptions { AvailableTools = [.. tools] },
            Agents = new SessionAgentOptions
            {
                Definitions =
                [
                    new CustomAgentConfig
                    {
                        Name = AgentName,
                        DisplayName = "Recenzent bezpieczeństwa",
                        Description = "Ocenia diff jednej usługi pod kątem nagłówków bezpieczeństwa; tylko odczyt.",
                        Prompt = Prompts.Load("recenzent", promptsDirectory).Replace("{{usluga}}", worker.Service, StringComparison.Ordinal),
                        Tools = [.. tools],
                        Infer = false,
                    },
                ],
                Selected = AgentName,
            },
            Permissions = new SessionPermissionOptions { OnRequest = WorkerPolicy.OnReviewerRequest },
        };
        if (workingDirectory is not null)
            options.WorkingDirectory = workingDirectory;
        return options;
    }

    public static async Task<GateResult> ReviewAsync(CopilotClient client, AppOptions appOptions, Worker worker, string diff,
        string promptsDirectory, string eventsDirectory, IReadOnlyList<string> tools, string? workingDirectory, CancellationToken ct)
    {
        var prompt = ContainerGates.ReviewPrompt(Prompts.Load("recenzja-zadanie", promptsDirectory), worker, diff);
        if (tools.Count == 0)
            prompt += "\nNie masz narzędzi plikowych: oceniaj wyłącznie na podstawie powyższego diffu.";

        await using var session = await client.CreateSessionAsync(CreateSessionOptions(appOptions, worker, promptsDirectory, tools, workingDirectory), ct);
        using var log = SessionEventLog.Attach(session, eventsDirectory);
        log.EventReceived += _ => worker.Touch();
        log.ToolCompleted += invocation => worker.Report($"recenzent: {invocation.ToolName}{(invocation.Success ? "" : " (odmowa)")}");

        var limit = TimeSpan.FromSeconds(Math.Max(60, appOptions.Limits.TurnTimeoutSeconds));
        var turn = await session.TurnAsync<ReviewVerdict>(prompt, Json.Options, limit, ContainerGates.Validate, log, ct);
        if (!turn.Ok || turn.Value is null)
            return new GateResult(false, $"recenzent nie zwrócił poprawnego werdyktu ({turn.Status}): {string.Join("; ", turn.Errors)}");
        return ContainerGates.EvaluateReview(turn.Value);
    }
}
