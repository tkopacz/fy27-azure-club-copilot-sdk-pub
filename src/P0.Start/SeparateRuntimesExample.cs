using System.Diagnostics;
using Microsoft.Copilot;

namespace AzureClub.P0.Start;

/// <summary>Osobny klient, proces runtime i katalog danych dla każdej sesji.</summary>
public static class SeparateRuntimesExample
{
    public static async Task<int> RunAsync(StartArguments args, string dataDirectory, TextWriter output, CancellationToken ct, OpenRouterSettings? openRouter = null)
    {
        var options = SessionSetup.Create(args, openRouter);
        var root = Path.Combine(dataDirectory, "p0-separate", Guid.NewGuid().ToString("N"));
        var directoryA = Path.Combine(root, "A");
        var directoryB = Path.Combine(root, "B");
        Directory.CreateDirectory(directoryA);
        Directory.CreateDirectory(directoryB);
        output.WriteLine($"Osobny runtime dla każdej sesji; tryb: {args.Mode}, dostawca modelu: {(args.OpenRouter ? "OpenRouter (BYOK)" : "GitHub Copilot")}, model: {openRouter?.Model ?? options.Model}");
        output.WriteLine($"Stan A: {directoryA}");
        output.WriteLine($"Stan B: {directoryB}");
        output.WriteLine("Katalogi pozostają na dysku, aby można było wznowić sesje.");

        var childArgs = args with { Runtime = RuntimeKind.ChildProcess };
        var markerA = $"ALFA-{Guid.NewGuid():N}";
        var markerB = $"BETA-{Guid.NewGuid():N}";
        var timer = Stopwatch.StartNew();
        await using var clientB = new CopilotClient(ClientSetup.ForRun(childArgs, directoryB));
        await clientB.StartAsync(ct);
        await using var sessionB = await clientB.CreateSessionAsync(options, ct);
        output.WriteLine($"Start runtime i sesji B: {timer.ElapsedMilliseconds} ms; sesja B: {sessionB.SessionId}");

        string sessionIdA;
        await using (var clientA = new CopilotClient(ClientSetup.ForRun(childArgs, directoryA)))
        {
            timer.Restart();
            await clientA.StartAsync(ct);
            await using var sessionA = await clientA.CreateSessionAsync(options, ct);
            sessionIdA = sessionA.SessionId;
            output.WriteLine($"Start runtime i sesji A: {timer.ElapsedMilliseconds} ms; sesja A: {sessionIdA}");
            if (!await StartExample.SendAsync(sessionA, $"Nazwa mojego fikcyjnego projektu to {markerA}. Odpowiedz krótko.", "A", output, ct) ||
                !await StartExample.SendAsync(sessionB, $"Nazwa mojego fikcyjnego projektu to {markerB}. Odpowiedz krótko.", "B", output, ct)) return 1;

            var historyA = await sessionA.GetEventsAsync(ct);
            var historyB = await sessionB.GetEventsAsync(ct);
            var aHasA = StartExample.HasMarker(historyA, markerA);
            var bHasB = StartExample.HasMarker(historyB, markerB);
            var aHasB = StartExample.HasMarker(historyA, markerB);
            var bHasA = StartExample.HasMarker(historyB, markerA);
            output.WriteLine($"Historia A zawiera nazwę B: {aHasB}; historia B zawiera nazwę A: {bHasA}.");
            if (!aHasA || !bHasB || aHasB || bHasA)
            {
                output.WriteLine("Błąd: historie nie zawierają oczekiwanych wiadomości lub nie są rozdzielone.");
                return 1;
            }
        }

        output.WriteLine("Runtime A zatrzymany; runtime B nadal działa.");
        if (!await StartExample.SendAsync(sessionB, "Jaką nazwę fikcyjnego projektu podałem w tej rozmowie?", "B po zatrzymaniu A", output, ct)) return 1;
        output.WriteLine("Przykład narzędzi wybranego trybu:");
        if (!await StartExample.SendAsync(sessionB, args.Prompt, "B", output, ct)) return 1;
        output.WriteLine("Czekam 3 sekundy, a następnie uruchamiam nowy runtime A z jego katalogiem danych.");
        await Task.Delay(TimeSpan.FromSeconds(3), ct);
        await using var restartedA = new CopilotClient(ClientSetup.ForRun(childArgs, directoryA));
        await restartedA.StartAsync(ct);
        await using var resumedA = await restartedA.ResumeSessionAsync(sessionIdA, SessionSetup.Resume(options), ct);
        var restored = StartExample.HasMarker(await resumedA.GetEventsAsync(ct), markerA);
        output.WriteLine($"Wznowiono A: {resumedA.SessionId}; historia zawiera nazwę A: {restored} ({markerA}).");
        if (!restored) return 1;
        return await StartExample.SendAsync(resumedA, "Jaką nazwę fikcyjnego projektu podałem wcześniej w tej rozmowie?", "A wznowiona", output, ct) ? 0 : 1;
    }
}
