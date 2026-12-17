using System.Text.Json;
using Microsoft.Agents.AI.Workflows;

namespace AzureClub.P5.CreditProcess;

public sealed record InProcessRunResult(ProcessResult? Result, IReadOnlyList<string> Executed, IReadOnlyList<string> Requests, int Checkpoints, string? Error);

/// <summary>Uruchomienie procesu w pamięci (Microsoft.Agents.AI.Workflows) z checkpointami; odpowiedzi na RequestPort dostarcza wywołujący.</summary>
public static class InProcessRunner
{
    /// <param name="respond">Odpowiedź na żądanie (np. z skrzynki decyzji albo skryptu testu).</param>
    /// <param name="checkpoints">Menedżer checkpointów (pamięć albo katalog); null = <see cref="CheckpointManager.CreateInMemory"/>.</param>
    public static async Task<InProcessRunResult> RunAsync(Workflow workflow, ApplicationReceived input,
        Func<ExternalRequest, CancellationToken, Task<object>> respond, CheckpointManager? checkpoints = null,
        Action<WorkflowEvent>? observer = null, CancellationToken ct = default)
    {
        checkpoints ??= CheckpointManager.CreateInMemory();
        var executed = new List<string>();
        var requests = new List<string>();
        ProcessResult? result = null;
        string? error = null;

        await using var run = await InProcessExecution.RunStreamingAsync(workflow, input, checkpoints, $"kredyt-{input.ApplicationId}", ct);
        await foreach (var evt in run.WatchStreamAsync(ct))
        {
            observer?.Invoke(evt);
            switch (evt)
            {
                case ExecutorCompletedEvent completed:
                    executed.Add(completed.ExecutorId);
                    break;
                case RequestInfoEvent request:
                    requests.Add(request.Request.PortInfo.PortId);
                    var data = await respond(request.Request, ct);
                    await run.SendResponseAsync(request.Request.CreateResponse(data));
                    break;
                case WorkflowOutputEvent output when output.Data is ProcessResult r:
                    result = r;
                    break;
                case WorkflowErrorEvent workflowError:
                    error = workflowError.Exception?.ToString() ?? workflowError.Data?.ToString();
                    break;
            }
        }

        return new InProcessRunResult(result, executed, requests, run.Checkpoints.Count, error);
    }
}
