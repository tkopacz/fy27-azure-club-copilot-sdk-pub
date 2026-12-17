using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Microsoft.Copilot;
using Microsoft.Copilot.Rpc;

namespace AzureClub.P4.Factory;

/// <summary>Repozytorium, w którym pracują workerzy chmurowi: <c>wlasciciel/nazwa</c> i gałąź bazowa.</summary>
public sealed record CloudRepository(string Owner, string Name, string Branch)
{
    public string FullName => $"{Owner}/{Name}";

    public static CloudRepository Parse(string? repo, string branch)
    {
        var parts = (repo ?? "").Trim().Split('/');
        if (parts.Length != 2 || parts.Any(string.IsNullOrWhiteSpace))
            throw new FormatException($"backend chmurowy wymaga repozytorium w formie --repo wlasciciel/nazwa (podano: „{repo}”)");
        return new CloudRepository(parts[0].Trim(), parts[1].Trim(), string.IsNullOrWhiteSpace(branch) ? "main" : branch.Trim());
    }
}

public sealed record PreflightResult(bool Ok, string Message);

/// <summary>Zbiorczy wynik checków (GitHub Actions) pull requesta: <see cref="Completed"/> = żaden nie jest w toku; <see cref="Unavailable"/> = chwilowy błąd odczytu (do ponowienia).</summary>
public sealed record StatusChecks(bool Completed, bool Ok, string Description, bool Unavailable = false);

/// <summary>Chwilowy błąd odczytu GitHub (po ponowieniach): wynik bramki jest wtedy nierozstrzygnięty, a nie negatywny.</summary>
public sealed class GitHubReadException(string message) : Exception(message);

/// <summary>Odczyt stanu GitHub bez skutków ubocznych (GET): sprawdzenie dostępu, wyszukanie PR, checki, diff.</summary>
public interface IGitHubReader
{
    Task<PreflightResult> PreflightAsync(CloudRepository repo, CancellationToken ct);

    /// <summary>
    /// Otwarty pull request utworzony przez agenta po <paramref name="since"/>, z pominięciem <paramref name="skip"/> (należących do innych workerów);
    /// null, gdy go nie ma albo gdy pasuje więcej niż jeden i nie da się ich rozróżnić.
    /// </summary>
    Task<string?> FindPrAsync(CloudRepository repo, DateTimeOffset since, IReadOnlyCollection<string> skip, CancellationToken ct);

    Task<StatusChecks> StatusChecksAsync(CloudRepository repo, string prUrl, CancellationToken ct);

    Task<string> DiffAsync(CloudRepository repo, string prUrl, CancellationToken ct);

    /// <summary>Ścieżki wszystkich plików zmienionych w pull requeście (także poprzednie nazwy przy zmianie nazwy), względem korzenia repozytorium.</summary>
    Task<IReadOnlyList<string>> FilesAsync(CloudRepository repo, string prUrl, CancellationToken ct);
}

/// <summary>Sesja zdalnego workera w chmurze GitHub (<c>CreateSessionOptions.Cloud</c>).</summary>
public interface ICloudSession : IAsyncDisposable
{
    string Id { get; }

    /// <summary>Czeka na <c>session.start</c> wyemitowane przez wskazanego producenta (zdalny worker łączy się kilka sekund po utworzeniu sesji).</summary>
    Task WaitForStartAsync(string producer, TimeSpan limit, CancellationToken ct);

    /// <summary>Wysyła prompt i czeka na koniec tury; zwraca zebrany tekst (odpowiedzi i wyniki narzędzi), w którym szukamy linku do PR.</summary>
    Task<string?> SendAsync(string prompt, CancellationToken ct);
}

public interface ICloudSessionFactory
{
    Task<ICloudSession> CreateAsync(CloudRepository repo, Worker worker, CancellationToken ct);
}

public sealed class CloudOptions
{
    public TimeSpan StartTimeout { get; set; } = TimeSpan.FromSeconds(90);

    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(15);

    public TimeSpan ChecksTimeout { get; set; } = TimeSpan.FromMinutes(15);
}

/// <summary>
/// Backend chmurowy: worker to sesja w sandboxie chmurowym GitHub (cloud agent), która pracuje na repozytorium i otwiera pull request.
/// Host nie dotyka gałęzi: bramka testów to checki PR, bramka recenzji to recenzent czytający diff pobrany przez host,
/// a scalenie zatwierdza człowiek.
/// </summary>
public sealed class CloudBackend(ICloudSessionFactory factory, IGitHubReader github, CloudRepository repo,
    Func<Worker, string, Task<GateResult>> reviewer, CloudOptions options, Action<string>? log = null) : IWorkerBackend
{
    public const string AgentProducer = "copilot-agent";

    private readonly ConcurrentDictionary<string, ICloudSession> _sessions = new();
    private readonly ConcurrentDictionary<string, string> _assignedPrs = new();

    public string Name => "chmura";

    public static string LinkMissionControl(string sessionId) => $"https://github.com/copilot/tasks/{sessionId}";

    /// <summary>Pierwszy link do pull requesta w wskazanym repozytorium; linki do innych repozytoriów są ignorowane.</summary>
    public static string? FindPr(string? text, CloudRepository repo)
    {
        if (string.IsNullOrEmpty(text))
            return null;
        var pattern = $@"https://github\.com/{Regex.Escape(repo.Owner)}/{Regex.Escape(repo.Name)}/pull/(\d+)";
        var match = Regex.Match(text, pattern, RegexOptions.IgnoreCase);
        return match.Success ? $"https://github.com/{repo.FullName}/pull/{match.Groups[1].Value}" : null;
    }

    public async Task RunAsync(Worker worker, CancellationToken ct)
    {
        var preflight = await github.PreflightAsync(repo, ct);
        worker.Report($"preflight {repo.FullName}@{repo.Branch}: {preflight.Message}");
        if (!preflight.Ok)
            throw new InvalidOperationException(preflight.Message);

        var start = DateTimeOffset.UtcNow;
        ICloudSession session;
        try
        {
            session = await factory.CreateAsync(repo, worker, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            throw new InvalidOperationException(
                $"nie udało się utworzyć sesji chmurowej dla {repo.FullName}: {e.Message}. " +
                "Wymagane: subskrypcja Copilot z uprawnieniem do cloud agent, polityki organizacji dopuszczające cloud sandboxes " +
                "i uprawnienia zapisu do repozytorium.", e);
        }
        _sessions[worker.Id] = session;

        try
        {
            await session.WaitForStartAsync(AgentProducer, options.StartTimeout, ct);
        }
        catch (TimeoutException)
        {
            throw new InvalidOperationException(
                $"zdalny worker nie przysłał session.start od {AgentProducer} w ciągu {options.StartTimeout.TotalSeconds:0} s (sesja {session.Id})");
        }

        worker.LinkMissionControl = LinkMissionControl(session.Id);
        worker.Report($"zdalny worker połączony (session.start od {AgentProducer}); Mission Control: {worker.LinkMissionControl}");

        await TurnAsync(worker, session, TaskPrompt(worker), start, ct);
    }

    public async Task ReviseAsync(Worker worker, string comments, CancellationToken ct)
    {
        if (!_sessions.TryGetValue(worker.Id, out var session))
            throw new InvalidOperationException($"worker {worker.Id} nie ma aktywnej sesji chmurowej");
        await TurnAsync(worker, session, comments + "\nWynik: zaktualizowany pull request.", DateTimeOffset.UtcNow, ct);
    }

    public async Task<GateResult> RunTestsAsync(Worker worker, CancellationToken ct)
    {
        if (worker.PrUrl is null)
            return new GateResult(false, "worker nie ma pull requesta: nie ma czego sprawdzić w checkach");

        var time = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            var checks = await github.StatusChecksAsync(repo, worker.PrUrl, ct);
            if (checks.Completed)
                return new GateResult(checks.Ok, $"checki pull requesta {(checks.Ok ? "zielone" : "czerwone")}: {checks.Description}");
            // Brak rozstrzygnięcia w limicie (checki w toku albo GitHub niedostępny): poprawka workera niczego by nie zmieniła.
            if (time.Elapsed >= options.ChecksTimeout)
                return new GateResult(false, $"checki pull requesta nie zakończyły się w ciągu {options.ChecksTimeout.TotalSeconds:0} s: {checks.Description}", Unavailable: true);
            await Task.Delay(options.PollInterval, ct);
        }
    }

    public async Task<GateResult> ReviewAsync(Worker worker, CancellationToken ct)
    {
        if (worker.PrUrl is null)
            return new GateResult(false, "worker nie ma pull requesta: nie ma diffu do recenzji");

        try
        {
            var outside = (await github.FilesAsync(repo, worker.PrUrl, ct)).Where(p => !CloudPolicy.IsFileInServiceDirectory(p, worker.Service)).ToList();
            if (outside.Count > 0)
                return new GateResult(false,
                    $"pull request zmienia pliki poza {Worker.ServiceDirectoryOf(worker.Service)}/**: {string.Join(", ", outside.Take(10))}" + (outside.Count > 10 ? $" (+{outside.Count - 10})" : "") +
                    ". Cofnij te zmiany; worker może zmieniać wyłącznie swój katalog.");

            var diff = await github.DiffAsync(repo, worker.PrUrl, ct);
            return await reviewer(worker, diff);
        }
        catch (GitHubReadException e)
        {
            return new GateResult(false, $"recenzja nie mogła się odbyć, bo GitHub jest chwilowo niedostępny: {e.Message}", Unavailable: true);
        }
    }

    public Task<string?> CreatePatchAsync(Worker worker, CancellationToken ct)
    {
        worker.Report($"obie bramki zaliczone; pull request czeka na akceptację człowieka: {worker.PrUrl}");
        return Task.FromResult<string?>(null);
    }

    public async Task StopAsync(Worker worker)
    {
        if (_sessions.TryRemove(worker.Id, out var session))
            await session.DisposeAsync();
    }

    private async Task TurnAsync(Worker worker, ICloudSession session, string prompt, DateTimeOffset since, CancellationToken ct)
    {
        worker.SetState(WorkerState.Working, "zdalny worker pracuje w sandboxie chmurowym");
        var response = await session.SendAsync(prompt, ct);
        // Poprawka aktualizuje istniejący pull request workera: agent nie musi podawać linku ponownie, a link do innego PR niczego nie zmienia.
        var pr = worker.PrUrl ?? FindPr(response, repo) ?? await SearchPrAsync(worker, since, ct);
        if (pr is null)
            throw new InvalidOperationException(
                $"agent chmurowy zakończył pracę, ale nie udało się jednoznacznie ustalić pull requesta w {repo.FullName} " +
                $"(brak linku w odpowiedzi, brak jednego pasującego pull requesta copilot/*); sprawdź Mission Control: {worker.LinkMissionControl}");

        var owner = _assignedPrs.GetOrAdd(pr, worker.Id);
        if (owner != worker.Id)
            throw new InvalidOperationException($"pull request {pr} jest już przypisany do workera {owner}; nie przypisuję go drugi raz workerowi {worker.Id}");

        worker.PrUrl = pr;
        log?.Invoke($"worker {worker.Id}: pull request {pr}");
        worker.Report($"pull request: {pr}");
    }

    // Awaria odczytu GitHub nie oznacza braku PR: komunikat ma to rozróżniać, bo worker kończy wtedy w stanie błędu.
    private async Task<string?> SearchPrAsync(Worker worker, DateTimeOffset since, CancellationToken ct)
    {
        try
        {
            return await github.FindPrAsync(repo, since, [.. _assignedPrs.Keys], ct);
        }
        catch (GitHubReadException ex)
        {
            throw new InvalidOperationException(
                $"agent chmurowy zakończył pracę, ale GitHub jest chwilowo niedostępny i nie udało się ustalić pull requesta w {repo.FullName}: {ex.Message}; " +
                $"sprawdź Mission Control: {worker.LinkMissionControl}", ex);
        }
    }

    private string TaskPrompt(Worker worker) =>
        $"{worker.Assignment}\nZmieniaj wyłącznie pliki w {Worker.ServiceDirectoryOf(worker.Service)}/. Nie ruszaj pozostałych usług ani workflow.\n" +
        "Wynik: pull request z opisem zmian i testów.";
}

/// <summary>
/// Zgody zdalnego workera: zapis wyłącznie w <c>services/&lt;usluga&gt;/**</c>. Korzeń zdalnego repozytorium jest nieznany,
/// więc ścieżkę rozpoznaje się po segmentach po normalizacji „.” i „..”: pierwszy segment <c>services</c> musi być bezpośrednio
/// przed <c>&lt;usluga&gt;</c> (zagnieżdżone <c>services/inna/services/&lt;usluga&gt;</c> nie przechodzi). To warstwa najlepszego wysiłku;
/// rozstrzygająca jest bramka recenzji, która sprawdza listę plików pull requesta względem korzenia repozytorium.
/// </summary>
public static class CloudPolicy
{
    public static PermissionVerdict Evaluate(PermissionRequest request, string service) => request switch
    {
        PermissionRequestWrite write => EvaluateWrite(write, service),
        PermissionRequestRead read => WorkerPolicy.EvaluateRead(read),
        PermissionRequestShell { RequestSandboxBypass: true } => PermissionVerdict.Deny("polecenie prosi o obejście piaskownicy"),
        PermissionRequestShell shell => EvaluateShell(shell, service),
        PermissionRequestUrl url => WorkerPolicy.EvaluateUrl(url),
        _ => PermissionVerdict.Deny($"rodzaj żądania „{request.Kind}” nie jest dozwolony w sesji workera"),
    };

    public static Func<PermissionRequest, PermissionInvocation, Task<PermissionDecision>> OnRequest(string service) =>
        (request, _) => Task.FromResult(Evaluate(request, service).ToDecision());

    /// <summary>
    /// Plik z listy zmian pull requesta (ścieżka POSIX względem korzenia repozytorium) leży w <c>services/&lt;usluga&gt;/</c>.
    /// Git nie dopuszcza segmentów „.” i „..”, więc ich obecność to ścieżka niezgodna z listą GitHub; <c>\</c> jest zwykłym znakiem nazwy.
    /// </summary>
    public static bool IsFileInServiceDirectory(string relativePath, string service)
    {
        var segments = relativePath.Split('/');
        return segments.Length >= 3 && segments[0] == "services" && segments[1] == service
            && segments.All(s => s.Length > 0 && s is not ("." or ".."));
    }

    private static PermissionVerdict EvaluateWrite(PermissionRequestWrite write, string service)
    {
        var paths = WorkerPolicy.WritePaths(write);
        if (paths.Count == 0)
            return PermissionVerdict.Deny($"zapis bez ścieżki; dozwolony tylko w {Worker.ServiceDirectoryOf(service)}/**");
        var outside = paths.FirstOrDefault(s => !IsInServiceDirectory(s, service));
        return outside is null
            ? PermissionVerdict.Allow
            : PermissionVerdict.Deny($"zapis poza katalogiem usługi: {outside}; dozwolony tylko w {Worker.ServiceDirectoryOf(service)}/**");
    }

    private static PermissionVerdict EvaluateShell(PermissionRequestShell shell, string service)
    {
        if (shell.HasWriteFileRedirection)
        {
            var outside = (shell.PossiblePaths ?? []).FirstOrDefault(s => !IsInServiceDirectory(s, service) && !IsInTmp(s));
            if (outside is not null)
                return PermissionVerdict.Deny($"przekierowanie zapisu poza katalog usługi: {outside}; dozwolone tylko w {Worker.ServiceDirectoryOf(service)}/**");
        }
        return PermissionVerdict.Allow;
    }

    private static bool IsInTmp(string path)
    {
        var segments = Segments(path);
        return path.StartsWith('/') && segments.Count > 1 && segments[0] == "tmp";
    }

    private static bool IsInServiceDirectory(string path, string service)
    {
        var segments = Segments(path);
        var index = segments.IndexOf("services");
        return index >= 0 && index + 2 < segments.Count && segments[index + 1] == service;
    }

    // Zdalny worker działa na Linuksie: „\” jest zwykłym znakiem nazwy, a nie separatorem.
    private static List<string> Segments(string path)
    {
        var segments = new List<string>();
        foreach (var segment in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == ".")
                continue;
            if (segment == "..")
            {
                if (segments.Count > 0)
                    segments.RemoveAt(segments.Count - 1);
                continue;
            }
            segments.Add(segment);
        }
        return segments;
    }
}
