using Microsoft.Copilot;

namespace AzureClub.P0.Start;

public enum StartCommand
{
    Run,
    All,
    Server,
    Help,
}

/// <summary>Gdzie działa runtime Copilot, z którym rozmawia klient.</summary>
public enum RuntimeKind
{
    /// <summary>Biblioteka natywna runtime załadowana do tego procesu (FFI), bez procesu potomnego.</summary>
    InProcess,

    /// <summary>Runtime z pakietu SDK uruchomiony jako proces potomny; rozmowa przez stdin/stdout.</summary>
    ChildProcess,

    /// <summary>Wspólny runtime uruchomiony wcześniej poleceniem <c>serwer</c>; klient łączy się przez TCP i nie zarządza jego życiem.</summary>
    SharedServer,
}

/// <summary>Argumenty przykładu 00. Nazwy opcji i wartości są częścią CLI (po polsku), typy po angielsku.</summary>
public sealed record StartArguments(
    StartCommand Command,
    CopilotClientMode Mode,
    RuntimeKind Runtime,
    string Host,
    int Port,
    string? Token,
    string Model,
    string Prompt)
{
    public bool Demo { get; init; }
    public bool SeparateRuntimesDemo { get; init; }
    public bool OpenRouter { get; init; }
    public const int DefaultPort = 4400;
    public const string TokenVariable = "P0_TOKEN";

    public static string DefaultPrompt(CopilotClientMode mode) => mode == CopilotClientMode.CodingAgent
        ? "Wypisz pliki w bieżącym katalogu i jednym zdaniem powiedz, co to za projekt."
        : "Która jest teraz godzina? Użyj narzędzia i odpowiedz jednym zdaniem.";

    public static string Usage => """
        Przykład 00 — pierwsze kroki z GitHub Copilot SDK

          dotnet run --project src/P0.Start -- [--wszystkie] [--openrouter] [--model auto]
          dotnet run --project src/P0.Start -- [--tryb empty|coding-agent] [--runtime w-procesie|potomny|serwer] [--model auto] ["pytanie"]
          dotnet run --project src/P0.Start -- serwer [--port 4400] [--token sekret]

          --wszystkie           lokalne przykłady po kolei (domyślnie), bez serwera; OpenRouter tylko z --openrouter
          --tryb empty          klient bez domyślnych funkcji: jawna allow-lista narzędzi (tu: jedno własne narzędzie)
          --tryb coding-agent   domyślne ustawienia jak w Copilot CLI: wbudowane narzędzia (pliki, powłoka); zgody — tylko odczyt
          --runtime w-procesie  runtime załadowany do tego procesu (domyślnie)
          --runtime potomny     runtime jako proces potomny (stdio)
          --runtime serwer      połączenie TCP ze wspólnym runtime uruchomionym poleceniem „serwer” (--host, --port, --token lub P0_TOKEN)
          --demo                dwie rozmowy na jednym runtime i wznowienie pierwszej
          --demo-osobne         dwa osobne procesy runtime, po jednym na sesję (bez --runtime i --demo)
          --openrouter          BYOK: OPENROUTER_API_KEY i OPENROUTER_MODEL w środowisku lub src/P0.Start/.env
          serwer                uruchamia wspólny runtime nasłuchujący na TCP i czeka na Ctrl+C
        """;

    public static StartArguments Parse(IReadOnlyList<string> args, string? environmentToken)
    {
        var command = StartCommand.Run;
        var mode = CopilotClientMode.Empty;
        var runtime = RuntimeKind.InProcess;
        var host = "127.0.0.1";
        var port = DefaultPort;
        var token = environmentToken;
        var model = "auto";
        var demo = false;
        var separateRuntimesDemo = false;
        var runtimeSpecified = false;
        var modeSpecified = false;
        var all = false;
        var serverOptionSpecified = false;
        var openRouter = false;
        var words = new List<string>();

        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            switch (arg)
            {
                case "--help" or "-h" or "pomoc":
                    command = StartCommand.Help;
                    break;
                case "serwer" when i == 0:
                    command = StartCommand.Server;
                    break;
                case "--tryb":
                    modeSpecified = true;
                    mode = Value(args, ref i) switch
                    {
                        "empty" => CopilotClientMode.Empty,
                        "coding-agent" => CopilotClientMode.CodingAgent,
                        var other => throw new ArgumentException($"Nieznany tryb „{other}”; dozwolone: empty, coding-agent."),
                    };
                    break;
                case "--runtime":
                    runtimeSpecified = true;
                    runtime = Value(args, ref i) switch
                    {
                        "w-procesie" => RuntimeKind.InProcess,
                        "potomny" => RuntimeKind.ChildProcess,
                        "serwer" => RuntimeKind.SharedServer,
                        var other => throw new ArgumentException($"Nieznany runtime „{other}”; dozwolone: w-procesie, potomny, serwer."),
                    };
                    break;
                case "--host":
                    serverOptionSpecified = true;
                    host = Value(args, ref i);
                    break;
                case "--port":
                    serverOptionSpecified = true;
                    var text = Value(args, ref i);
                    if (!int.TryParse(text, out port) || port is < 1 or > 65535)
                        throw new ArgumentException($"Port „{text}” musi być liczbą od 1 do 65535.");
                    break;
                case "--token":
                    serverOptionSpecified = true;
                    token = Value(args, ref i);
                    break;
                case "--model":
                    model = Value(args, ref i);
                    break;
                case "--wszystkie":
                    all = true;
                    break;
                case "--demo":
                    demo = true;
                    break;
                case "--demo-osobne":
                    separateRuntimesDemo = true;
                    break;
                case "--openrouter":
                    openRouter = true;
                    break;
                default:
                    if (arg.StartsWith("--", StringComparison.Ordinal))
                        throw new ArgumentException($"Nieznana opcja „{arg}”.");
                    words.Add(arg);
                    break;
            }
        }

        if (separateRuntimesDemo && (demo || runtimeSpecified || serverOptionSpecified || command == StartCommand.Server))
            throw new ArgumentException("--demo-osobne nie można łączyć z --demo, --runtime, opcjami serwera ani poleceniem serwer.");
        var singleExample = demo || separateRuntimesDemo || runtimeSpecified || modeSpecified || words.Count > 0;
        if (all && (singleExample || command == StartCommand.Server))
            throw new ArgumentException("--wszystkie nie można łączyć z wyborem pojedynczego przykładu ani poleceniem serwer.");
        if (command == StartCommand.Run && (all || !singleExample))
            command = StartCommand.All;
        if (command == StartCommand.All && serverOptionSpecified)
            throw new ArgumentException("--wszystkie nie używa serwera; --host, --port i --token wymagają osobnego przykładu z --runtime serwer.");

        if (command == StartCommand.Server)
            token ??= Guid.NewGuid().ToString("N");
        else if (command == StartCommand.Run && runtime == RuntimeKind.SharedServer && string.IsNullOrWhiteSpace(token))
            throw new ArgumentException($"Połączenie ze wspólnym serwerem wymaga tokenu: --token albo zmienna {TokenVariable} (wypisuje go polecenie „serwer”).");

        var prompt = words.Count > 0 ? string.Join(' ', words) : DefaultPrompt(mode);
        return new StartArguments(command, mode, runtime, host, port, token, model, prompt)
        {
            Demo = demo, SeparateRuntimesDemo = separateRuntimesDemo, OpenRouter = openRouter,
        };
    }

    private static string Value(IReadOnlyList<string> args, ref int i)
    {
        if (i + 1 >= args.Count || args[i + 1].StartsWith("--", StringComparison.Ordinal))
            throw new ArgumentException($"Opcja „{args[i]}” wymaga wartości.");
        return args[++i];
    }
}
