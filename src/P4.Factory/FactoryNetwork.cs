using System.Text.RegularExpressions;

namespace AzureClub.P4.Factory;

/// <summary>
/// Infrastruktura sieciowa fabryki: sieć <c>fabryka-net</c> (<c>--internal</c>, bez wyjścia na świat), obrazy workera i proxy
/// oraz kontener proxy z allow-listą domen, jedyną drogą workerów na zewnątrz.
/// </summary>
public sealed partial class FactoryNetwork(IPodman podman, FactoryOptions options, string srcDirectory, string proxyDirectory, Action<string>? log = null)
{
    private static readonly TimeSpan ShortTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan BuildTimeout = TimeSpan.FromMinutes(20);
    private readonly SemaphoreSlim _lock = new(1, 1);
    private bool _ready;

    public string ProxyAddress => $"http://{options.ProxyContainer}:{options.ProxyPort}";

    public async Task EnsureAsync(CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            if (_ready)
                return;

            if (!(await Run(["network", "exists", options.Network], ShortTimeout, ct)).Ok)
            {
                log?.Invoke($"sieć {options.Network}: tworzenie (--internal)");
                await Require(["network", "create", "--internal", options.Network], ShortTimeout, ct);
            }

            await EnsureImageAsync(options.WorkerImage, srcDirectory, ct);
            await EnsureImageAsync(options.ProxyImage, proxyDirectory, ct);
            await EnsureProxyAsync(ct);
            _ready = true;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Zawsze <c>podman build</c>: bez zmian w kontekście warstwy idą z cache (sekundy), a po zmianie Dockerfile, allow-listy
    /// czy NuGet.Config obraz nie zostaje nieaktualny.
    /// </summary>
    private async Task EnsureImageAsync(string image, string directory, CancellationToken ct)
    {
        log?.Invoke($"obraz {image}: budowanie z {directory} (warstwy z cache, jeśli bez zmian)");
        await Require(["build", "-t", image, directory], BuildTimeout, ct);
    }

    private async Task EnsureProxyAsync(CancellationToken ct)
    {
        if ((await Run(["container", "exists", options.ProxyContainer], ShortTimeout, ct)).Ok && !await ProxyFromOldImageAsync(ct))
        {
            var state = await Run(["inspect", "--format", "{{.State.Running}}", options.ProxyContainer], ShortTimeout, ct);
            if (!state.Output.Trim().Equals("true", StringComparison.OrdinalIgnoreCase))
                await Require(["start", options.ProxyContainer], ShortTimeout, ct);
        }
        else
        {
            // Proxy jest w dwóch sieciach: DNS sieci --internal odpowiada NXDOMAIN na nazwy zewnętrzne, a kolejność serwerów
            // w resolv.conf nie jest stała. Dlatego squid dostaje resolver sieci podman jawnie (P4_DNS → dns_nameservers).
            var dns = await PodmanNetworkResolverAsync(ct);
            await Require(["run", "-d", "--name", options.ProxyContainer, "--network", options.Network, "--network", "podman",
                "--dns", dns, "-e", $"P4_DNS={dns}", options.ProxyImage], ShortTimeout, ct);
        }

        for (var attempt = 0; attempt < 30; attempt++)
        {
            if ((await Run(["exec", options.ProxyContainer, "squid", "-k", "check"], ShortTimeout, ct)).Ok)
                return;
            await Task.Delay(TimeSpan.FromSeconds(1), ct);
        }
        throw new InvalidOperationException($"proxy {options.ProxyContainer} nie wystartował w ciągu 30 s");
    }

    /// <summary>Kontener proxy z poprzedniej wersji obrazu (np. przed zmianą allow-listy) jest usuwany, żeby powstał z aktualnego.</summary>
    private async Task<bool> ProxyFromOldImageAsync(CancellationToken ct)
    {
        var container = await Run(["inspect", "--format", "{{.Image}}", options.ProxyContainer], ShortTimeout, ct);
        var image = await Run(["image", "inspect", "--format", "{{.Id}}", options.ProxyImage], ShortTimeout, ct);
        if (container.Ok && image.Ok && container.Output.Trim() == image.Output.Trim())
            return false;

        log?.Invoke($"proxy {options.ProxyContainer}: kontener ze starszego obrazu — odtwarzanie");
        await Require(["rm", "-f", options.ProxyContainer], ShortTimeout, ct);
        return true;
    }

    private async Task<string> PodmanNetworkResolverAsync(CancellationToken ct)
    {
        var result = await Require(["run", "--rm", "--network", "podman", "--entrypoint", "cat", options.ProxyImage, "/etc/resolv.conf"], ShortTimeout, ct);
        var match = Resolver().Match(result.Output);
        return match.Success
            ? match.Groups[1].Value
            : throw new InvalidOperationException("nie znaleziono resolvera (nameserver) w sieci podman; proxy nie ma jak rozwiązywać nazw");
    }

    /// <summary>Usuwa podane kontenery, proxy i sieć; brak obiektu nie jest błędem.</summary>
    public async Task CleanupAsync(IEnumerable<string> containers, CancellationToken ct = default)
    {
        string[] names = [.. containers, options.ProxyContainer];
        await Run(["rm", "-f", .. names], ShortTimeout, ct);
        await Run(["network", "rm", options.Network], ShortTimeout, ct);
        _ready = false;
    }

    /// <summary>Usuwa wszystkie kontenery workerów (<c>w-&lt;id&gt;</c> i przekaźniki <c>w-&lt;id&gt;-relay</c>), proxy i sieć; cudzych kontenerów nie rusza.</summary>
    public async Task CleanupAllAsync(CancellationToken ct = default)
    {
        var list = await Run(["ps", "-a", "--format", "{{.Names}}"], ShortTimeout, ct);
        var workers = list.Output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(name => WorkerName().IsMatch(name));
        await CleanupAsync(workers, ct);
    }

    private Task<CommandResult> Run(IReadOnlyList<string> arguments, TimeSpan limit, CancellationToken ct) =>
        podman.RunAsync(arguments, limit, ct);

    private async Task<CommandResult> Require(IReadOnlyList<string> arguments, TimeSpan limit, CancellationToken ct)
    {
        var result = await Run(arguments, limit, ct);
        return result.Ok
            ? result
            : throw new InvalidOperationException($"podman {string.Join(' ', arguments)} zakończył się kodem {result.ExitCode}: {Masking.Mask(result.Combined)}");
    }

    [GeneratedRegex(@"^\s*nameserver\s+(\S+)", RegexOptions.Multiline)]
    private static partial Regex Resolver();

    [GeneratedRegex(@"^w-[0-9a-f]{4}(-relay)?$")]
    private static partial Regex WorkerName();
}
