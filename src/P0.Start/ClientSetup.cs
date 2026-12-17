using Microsoft.Copilot;

namespace AzureClub.P0.Start;

/// <summary>
/// Opcje klienta Copilot: dwie niezależne decyzje.
/// <list type="bullet">
/// <item><c>Mode</c> — strategia ustawień domyślnych: <c>Empty</c> (nic domyślnie, wymagane dla serwerów wielu użytkowników)
/// albo <c>CodingAgent</c> (jak Copilot CLI: wbudowane narzędzia działające na systemie hosta).</item>
/// <item><c>Runtime</c> — gdzie działa runtime: w procesie, w procesie potomnym albo na wspólnym serwerze TCP.</item>
/// </list>
/// </summary>
public static class ClientSetup
{
    /// <param name="dataDirectory">Katalog danych runtime (stan sesji, poświadczenia); tryb <c>Empty</c> wymaga go dla runtime zarządzanego przez klienta.</param>
    public static CopilotClientOptions ForRun(StartArguments args, string dataDirectory) => new()
    {
        Mode = args.Mode,
        Runtime = args.Runtime switch
        {
            RuntimeKind.InProcess => RuntimeConnection.ForInProcess(dataDirectory),
            RuntimeKind.ChildProcess => RuntimeConnection.ForSpawnedStdio(path: null, baseDirectory: dataDirectory),
            // Klient nie jest właścicielem wspólnego runtime: nie uruchamia go i nie zatrzymuje.
            RuntimeKind.SharedServer => RuntimeConnection.ForTcp(args.Host, args.Port, args.Token),
            _ => throw new ArgumentOutOfRangeException(nameof(args)),
        },
    };

    /// <summary>Właściciel wspólnego runtime: uruchamia proces potomny nasłuchujący na TCP; inne procesy łączą się przez <see cref="ForRun"/>.</summary>
    public static CopilotClientOptions ForServer(StartArguments args, string dataDirectory) => new()
    {
        Mode = CopilotClientMode.Empty,
        Runtime = RuntimeConnection.ForSpawnedTcp(args.Port, args.Token, baseDirectory: dataDirectory),
    };
}
