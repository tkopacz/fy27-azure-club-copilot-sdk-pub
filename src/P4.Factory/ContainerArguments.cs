namespace AzureClub.P4.Factory;

/// <summary>Polecenia <c>podman</c> dla kontenerów workera i jego przekaźnika portu. Sekrety wyłącznie jako nazwy zmiennych (<c>-e NAZWA</c>), wartości idą środowiskiem procesu.</summary>
public static class ContainerArguments
{
    public const string GitHubTokenVariable = "COPILOT_SDK_AUTH_TOKEN";
    public const string ConnectionTokenVariable = "COPILOT_CONNECTION_TOKEN";
    public const int RuntimePort = 4321;

    public static string WorkerName(string id) => $"w-{id}";

    public static string RelayName(string id) => $"w-{id}-relay";

    /// <summary>
    /// Polecenie hosta wykonywane w kontenerze workera (<c>podman exec</c>): bez tokenów w środowisku samego polecenia i z wyłączonymi
    /// hookami oraz fsmonitorem gita, które worker mógłby podłożyć w <c>.git/config</c>. Środowisko procesu runtime (PID 1) pozostaje
    /// widoczne dla użytkownika workera, więc kod uruchamiany przez testy izoluje <see cref="InSeparatePidNamespace"/>.
    /// </summary>
    public static IReadOnlyList<string> Exec(string container, string directory, params string[] command) =>
    [
        "exec",
        "-e", $"{GitHubTokenVariable}=",
        "-e", $"{ConnectionTokenVariable}=",
        "-e", "GIT_CONFIG_COUNT=2",
        "-e", "GIT_CONFIG_KEY_0=core.hooksPath", "-e", "GIT_CONFIG_VALUE_0=/dev/null",
        "-e", "GIT_CONFIG_KEY_1=core.fsmonitor", "-e", "GIT_CONFIG_VALUE_1=false",
        "-w", directory, container, .. command,
    ];

    /// <summary>
    /// Polecenie w nowej przestrzeni nazw procesów (<c>unshare --user --pid --mount-proc</c>): kod testów workera nie widzi procesu
    /// runtime Copilota, więc nie odczyta jego środowiska z <c>/proc/1/environ</c> (tokeny). Pliki nadal należą do użytkownika workera.
    /// </summary>
    public static string[] InSeparatePidNamespace(params string[] command) =>
        ["unshare", "--user", "--map-root-user", "--pid", "--fork", "--mount-proc", .. command];

    /// <summary>Kontener workera tylko w sieci <c>--internal</c>; <c>/dev/net/tun</c> jest potrzebny piaskownicy Copilota (slirp4netns).</summary>
    public static IReadOnlyList<string> Create(FactoryOptions options, Worker worker, string proxyAddress) =>
    [
        "create", "--name", WorkerName(worker.Id),
        "--network", options.Network,
        "--device", "/dev/net/tun",
        "-e", $"USLUGA={worker.Service}",
        "-e", $"ZADANIE_ID={worker.Id}",
        "-e", $"PORT_RUNTIME={RuntimePort}",
        "-e", $"HTTPS_PROXY={proxyAddress}",
        "-e", $"HTTP_PROXY={proxyAddress}",
        "-e", "NO_PROXY=localhost,127.0.0.1",
        "-e", ConnectionTokenVariable,
        "-e", GitHubTokenVariable,
        options.WorkerImage,
    ];

    public static IReadOnlyDictionary<string, string?> SecretEnvironment(string connectionToken, string gitHubToken) =>
        new Dictionary<string, string?>
        {
            [ConnectionTokenVariable] = connectionToken,
            [GitHubTokenVariable] = gitHubToken,
        };

    /// <summary>
    /// Publikacja portu (<c>-p</c>) nie działa w sieci <c>--internal</c>, więc port runtime workera wystawia kontener-przekaźnik
    /// (socat) podłączony do obu sieci i nasłuchujący tylko na loopbacku hosta.
    /// </summary>
    public static IReadOnlyList<string> Relay(FactoryOptions options, Worker worker, int hostPort) =>
    [
        "run", "-d", "--name", RelayName(worker.Id),
        "--network", options.Network,
        "--network", "podman",
        "-p", $"127.0.0.1:{hostPort}:{RuntimePort}",
        "--entrypoint", "socat",
        options.WorkerImage,
        $"TCP-LISTEN:{RuntimePort},fork,reuseaddr", $"TCP:{WorkerName(worker.Id)}:{RuntimePort}",
    ];
}
