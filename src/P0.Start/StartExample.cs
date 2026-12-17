using System.Net.Sockets;
using Microsoft.Copilot;

namespace AzureClub.P0.Start;

/// <summary>Najprostszy przebieg: klient → start runtime → sesja → jedna wiadomość → odpowiedź.</summary>
public static class StartExample
{
    public static readonly TimeSpan TurnTimeout = TimeSpan.FromMinutes(2);

    public static async Task<int> RunSessionAsync(StartArguments args, string dataDirectory, TextWriter output, CancellationToken ct, OpenRouterSettings? openRouter = null)
    {
        if (args.SeparateRuntimesDemo)
            return await SeparateRuntimesExample.RunAsync(args, dataDirectory, output, ct, openRouter);

        var options = SessionSetup.Create(args, openRouter);
        output.WriteLine($"tryb: {args.Mode}, runtime: {Describe(args)}, dostawca modelu: {(args.OpenRouter ? "OpenRouter (BYOK)" : "GitHub Copilot")}, model: {openRouter?.Model ?? options.Model}");

        await using var client = new CopilotClient(ClientSetup.ForRun(args, dataDirectory));
        await client.StartAsync(ct);
        if (args.Demo) return await RunIsolationDemoAsync(client, options, args, output, ct);

        await using var session = await client.CreateSessionAsync(options, ct);
        output.WriteLine($"sesja: {session.SessionId}");

        using var subscription = session.On<SessionEvent>(e =>
        {
            if (e is ToolExecutionStartEvent start)
                output.WriteLine($"  [narzędzie] {start.Data.ToolName}");
        });

        output.WriteLine($"> {args.Prompt}");
        var answer = await session.SendAndWaitAsync(args.Prompt, TurnTimeout, ct);
        output.WriteLine(answer?.Data.Content ?? "(brak odpowiedzi)");
        return answer is null ? 1 : 0;
    }

    private static async Task<int> RunIsolationDemoAsync(CopilotClient client, CreateSessionOptions options, StartArguments args, TextWriter output, CancellationToken ct)
    {
        output.WriteLine(args.Mode == CopilotClientMode.Empty
            ? "Empty: dostępne jest tylko jawnie dodane narzędzie podaj_godzine."
            : "CodingAgent: dostępne są wbudowane narzędzia runtime; polityka zgód pozwala tylko na odczyt.");
        var markerA = $"ALFA-{Guid.NewGuid():N}";
        var markerB = $"BETA-{Guid.NewGuid():N}";
        string id;
        await using (var a = await client.CreateSessionAsync(options, ct))
        await using (var b = await client.CreateSessionAsync(options, ct))
        {
            id = a.SessionId;
            output.WriteLine($"Rozmowa A: {a.SessionId}; rozmowa B: {b.SessionId} (jeden runtime)");
            if (!await SendAsync(a, $"Nazwa mojego fikcyjnego projektu to {markerA}. Odpowiedz krótko.", "A", output, ct) ||
                !await SendAsync(b, $"Nazwa mojego fikcyjnego projektu to {markerB}. Odpowiedz krótko.", "B", output, ct)) return 1;

            var historyA = await a.GetEventsAsync(ct);
            var historyB = await b.GetEventsAsync(ct);
            var aHasA = HasMarker(historyA, markerA);
            var bHasB = HasMarker(historyB, markerB);
            var aHasB = HasMarker(historyA, markerB);
            var bHasA = HasMarker(historyB, markerA);
            output.WriteLine($"Historia A zawiera nazwę B: {aHasB}; historia B zawiera nazwę A: {bHasA}.");
            if (!aHasA || !bHasB || aHasB || bHasA)
            {
                output.WriteLine("Błąd: historie nie zawierają oczekiwanych wiadomości lub nie są rozdzielone.");
                return 1;
            }
            if (!await SendAsync(b, "Jaką nazwę fikcyjnego projektu podałem w tej rozmowie?", "B", output, ct)) return 1;
            output.WriteLine("Przykład narzędzi wybranego trybu:");
            if (!await SendAsync(b, args.Prompt, "B", output, ct)) return 1;
        }

        output.WriteLine("Obiekty sesji zwolnione; czekam 3 sekundy przed wznowieniem A po identyfikatorze.");
        await Task.Delay(TimeSpan.FromSeconds(3), ct);
        await using var resumed = await client.ResumeSessionAsync(id, SessionSetup.Resume(options), ct);
        var restored = HasMarker(await resumed.GetEventsAsync(ct), markerA);
        output.WriteLine($"Wznowiono A: {resumed.SessionId}; historia zawiera nazwę A: {restored} ({markerA}).");
        if (!restored) return 1;
        return await SendAsync(resumed, "Jaką nazwę fikcyjnego projektu podałem wcześniej w tej rozmowie?", "A wznowiona", output, ct) ? 0 : 1;
    }

    internal static bool HasMarker(IReadOnlyList<SessionEvent> events, string marker) =>
        events.OfType<UserMessageEvent>().Any(e => e.Data.Content.Contains(marker, StringComparison.Ordinal));

    internal static async Task<bool> SendAsync(CopilotSession session, string prompt, string label, TextWriter output, CancellationToken ct)
    {
        using var subscription = session.On<SessionEvent>(e =>
        {
            if (e is ToolExecutionStartEvent start) output.WriteLine($"  [{label}: narzędzie] {start.Data.ToolName}");
        });
        output.WriteLine($"[{label}] > {prompt}");
        var answer = await session.SendAndWaitAsync(prompt, TurnTimeout, ct);
        output.WriteLine($"[{label}] {answer?.Data.Content ?? "(brak odpowiedzi)"}");
        return answer is not null;
    }

    /// <summary>Wspólny runtime: ten proces jest jego właścicielem; klienci w innych procesach łączą się przez TCP, dopóki działa.</summary>
    public static async Task<int> RunServerAsync(StartArguments args, string dataDirectory, CancellationToken ct)
    {
        await using var owner = new CopilotClient(ClientSetup.ForServer(args, dataDirectory));
        await owner.StartAsync(ct);

        Console.WriteLine($"Wspólny runtime Copilot nasłuchuje na 127.0.0.1:{args.Port}. Klient (w innym oknie):");
        Console.WriteLine($"  $env:{StartArguments.TokenVariable} = '{args.Token}'");
        Console.WriteLine($"  dotnet run --project src/P0.Start -- --runtime serwer --demo --port {args.Port}");
        Console.WriteLine("Enter albo Ctrl+C kończy pracę serwera (zatrzymuje też runtime).");

        // Enter albo Ctrl+C; zwolnienie klienta-właściciela (await using) zatrzymuje proces runtime.
        // Zamknięte wejście (ReadLine zwraca null: zadanie w tle, przekierowanie z NUL) nie jest sygnałem zatrzymania.
        var enter = Task.Run(async () =>
        {
            if (Console.ReadLine() is null)
                await Task.Delay(Timeout.Infinite, ct);
        }, CancellationToken.None);
        await Task.WhenAny(enter, Task.Delay(Timeout.Infinite, ct)).ConfigureAwait(false);
        Console.WriteLine("Zatrzymywanie wspólnego runtime…");
        return 0;
    }

    /// <summary>Czytelny komunikat dla typowych błędów startu; null = pokaż oryginalny wyjątek.</summary>
    public static string? DescribeFailure(Exception error, StartArguments args) => error switch
    {
        _ when error.Message.Contains("AUTHENTICATION_FAILED", StringComparison.Ordinal) =>
            $"Wspólny serwer odrzucił token. Użyj tokenu wypisanego przez polecenie „serwer” (--token albo zmienna {StartArguments.TokenVariable}).",
        SocketException { SocketErrorCode: SocketError.ConnectionRefused } =>
            $"Brak wspólnego serwera na {args.Host}:{args.Port}. Uruchom go najpierw w osobnym oknie: dotnet run --project src/P0.Start -- serwer --port {args.Port}",
        _ => null,
    };

    private static string Describe(StartArguments args) => args.Runtime switch
    {
        RuntimeKind.InProcess => "w procesie",
        RuntimeKind.ChildProcess => "proces potomny (stdio)",
        RuntimeKind.SharedServer => $"wspólny serwer {args.Host}:{args.Port}",
        _ => args.Runtime.ToString(),
    };
}
