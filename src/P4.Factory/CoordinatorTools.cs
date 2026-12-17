using System.ComponentModel;
using AzureClub.Shared;
using Microsoft.Copilot;
using Microsoft.Copilot.Rpc;
using Microsoft.Extensions.AI;

namespace AzureClub.P4.Factory;

/// <summary>Narzędzia koordynatora: jedyne, jakie ma jego sesja (brak narzędzi plikowych i shella). Reguły siedzą w <see cref="WorkerManager"/>.</summary>
public sealed class CoordinatorTools(WorkerManager manager)
{
    public static readonly IReadOnlyList<string> Names = ["start_worker", "get_worker", "list_workers", "run_gate"];

    public IReadOnlyList<AIFunction> Create() =>
    [
        Tools.Define("start_worker",
            "Uruchamia workera dla jednej usługi; zwraca workerId albo odmowę reguł (nieznana usługa, zajęty katalog, limit).",
            ([Description("Nazwa usługi: catalog, cart, orders lub payments")] string usluga,
                [Description("Pełna, samodzielna treść zadania dla workera, tylko o jego usłudze")] string zadanie) => StartWorker(usluga, zadanie),
            readOnly: false),

        Tools.Define("get_worker",
            "Zwraca stan workera, ostatnie zdarzenie, gałąź, zmienione pliki i wyniki bramek; czekajSekundy > 0 czeka na zmianę stanu.",
            async ([Description("Identyfikator z start_worker")] string workerId,
                [Description("Ile sekund czekać na zmianę stanu (0 = nie czekaj)")] int czekajSekundy = 0,
                CancellationToken ct = default) => await GetWorkerAsync(workerId, czekajSekundy, ct)),

        Tools.Define("list_workers",
            "Wymienia wszystkich workerów z usługą, stanem i ostatnim zdarzeniem.",
            () => ListWorkers()),

        Tools.Define("run_gate",
            "Uruchamia bramkę wykonywaną przez host: „testy” (dotnet test) albo „recenzja” (recenzent tylko do odczytu); tylko ona zamyka zadanie.",
            async ([Description("Identyfikator z start_worker")] string workerId,
                [Description("testy albo recenzja")] string bramka,
                CancellationToken ct = default) => await RunGateAsync(workerId, bramka, ct),
            readOnly: false),
    ];

    public string StartWorker(string service, string request)
    {
        var result = manager.Start(service, request);
        return result.Worker is null
            ? Tools.ResultJson(new { ok = false, kod = result.Code, odmowa = result.Refusal })
            : Tools.ResultJson(new { workerId = result.Worker.Id, backend = result.Worker.Backend, usluga = result.Worker.Service, galaz = result.Worker.Branch });
    }

    public async Task<string> GetWorkerAsync(string workerId, int waitSeconds, CancellationToken ct)
    {
        var worker = manager.Find(workerId);
        if (worker is null)
            return Tools.ResultJson(new { ok = false, blad = $"worker „{workerId}” nie istnieje; użyj list_workers" });

        var wait = Math.Clamp(waitSeconds, 0, manager.Options.MaxWaitSeconds);
        if (wait > 0)
            await manager.WaitForChangeAsync(worker, TimeSpan.FromSeconds(wait), ct);

        return Tools.ResultJson(new
        {
            workerId = worker.Id,
            usluga = worker.Service,
            stan = worker.State,
            ostatnieZdarzenie = worker.LastEvent,
            galaz = worker.Branch,
            prUrl = worker.PrUrl,
            linkMissionControl = worker.LinkMissionControl,
            zmienionePliki = worker.ChangedFiles,
            testy = worker.TestsOk is null ? null : new { ok = worker.TestsOk, podsumowanie = worker.TestsSummary },
            recenzja = worker.ReviewOk is null ? null : new { ok = worker.ReviewOk, podsumowanie = worker.ReviewSummary },
            plikLatki = worker.PatchFile,
            blad = worker.Error,
            zadanieZamkniete = worker.State == WorkerState.Closed,
        });
    }

    public string ListWorkers() => Tools.ResultJson(new
    {
        limit = manager.Options.MaxWorkers,
        workerzy = manager.Workers.Select(w => new
        {
            workerId = w.Id,
            usluga = w.Service,
            stan = w.State,
            ostatnieZdarzenie = w.LastEvent,
        }),
    });

    public async Task<string> RunGateAsync(string workerId, string gate, CancellationToken ct)
    {
        if (!GateNames.TryParse(gate, out var parsed))
            return Tools.ResultJson(new { ok = false, podsumowanie = "nieznana bramka; dozwolone: testy, recenzja", wznowiono = false, zadanieZamkniete = false });

        var result = await manager.RunGateAsync(workerId, parsed, ct);
        return Tools.ResultJson(new
        {
            ok = result.Ok,
            podsumowanie = result.Summary,
            wznowiono = result.Resumed,
            zadanieZamkniete = result.Closed,
        });
    }
}

/// <summary>Zgody koordynatora: tylko własne cztery narzędzia; wszystko inne (plik, shell, MCP, URL) → odmowa.</summary>
public static class CoordinatorPolicy
{
    public static PermissionVerdict Evaluate(PermissionRequest request) =>
        request is PermissionRequestCustomTool tool && CoordinatorTools.Names.Contains(tool.ToolName)
            ? PermissionVerdict.Allow
            : PermissionVerdict.Deny("koordynator ma wyłącznie narzędzia: " + string.Join(", ", CoordinatorTools.Names));

    public static Task<PermissionDecision> OnRequest(PermissionRequest request, PermissionInvocation invocation) =>
        Task.FromResult(Evaluate(request).ToDecision());
}
