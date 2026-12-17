using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AzureClub.Shared;
using Microsoft.Copilot;

namespace AzureClub.P4.Factory;

/// <summary>
/// Odczyt GitHub przez <c>gh api</c> (wyłącznie GET: brak skutków ubocznych). Rozpoznaje typowe błędy (brak repozytorium lub uprawnień,
/// brak logowania, brak <c>gh</c>) i opisuje je po polsku, zanim fabryka uruchomi zdalnego agenta.
/// </summary>
public sealed class GitHubCli : IGitHubReader
{
    private readonly Func<IReadOnlyList<string>, CancellationToken, Task<CommandResult>> _gh;
    private readonly int _maxDiffChars;
    private readonly TimeSpan _retryDelay;
    private readonly int _attempts;

    public GitHubCli(Func<IReadOnlyList<string>, CancellationToken, Task<CommandResult>>? gh = null, int maxDiffChars = 60_000,
        TimeSpan? retryDelay = null, int attempts = 3)
    {
        _gh = gh ?? RunGh;
        _maxDiffChars = maxDiffChars;
        _retryDelay = retryDelay ?? TimeSpan.FromSeconds(3);
        _attempts = Math.Max(1, attempts);
    }

    public async Task<PreflightResult> PreflightAsync(CloudRepository repo, CancellationToken ct)
    {
        var result = await _gh(["api", $"repos/{repo.FullName}"], ct);
        if (!result.Ok)
            return new PreflightResult(false, DescribeError(result, $"repozytorium {repo.FullName}"));

        using var json = ParseJson(result.Output);
        if (json is not null)
        {
            var root = json.RootElement;
            if (root.TryGetProperty("archived", out var archived) && archived.ValueKind == JsonValueKind.True)
                return new PreflightResult(false, $"repozytorium {repo.FullName} jest zarchiwizowane: agent nie może w nim pracować");
            if (root.TryGetProperty("permissions", out var permissions)
                && permissions.TryGetProperty("push", out var push) && push.ValueKind == JsonValueKind.False)
                return new PreflightResult(false, $"konto zalogowane w gh nie ma uprawnień zapisu do {repo.FullName}: cloud agent nie otworzy pull requesta");
        }

        var branch = await _gh(["api", $"repos/{repo.FullName}/branches/{Uri.EscapeDataString(repo.Branch)}"], ct);
        if (!branch.Ok)
            return new PreflightResult(false, DescribeError(branch, $"gałąź {repo.Branch} w {repo.FullName}"));

        return new PreflightResult(true, $"dostęp potwierdzony ({repo.FullName}, gałąź {repo.Branch} istnieje, zapis dozwolony)");
    }

    public async Task<string?> FindPrAsync(CloudRepository repo, DateTimeOffset since, IReadOnlyCollection<string> skip, CancellationToken ct)
    {
        var result = await ReadWithRetriesAsync(["api", $"repos/{repo.FullName}/pulls?state=open&sort=created&direction=desc&per_page=30"], $"pull requesty {repo.FullName}", ct);
        using var json = ParseJson(result.Output);
        if (json is null || json.RootElement.ValueKind != JsonValueKind.Array)
            return null;

        var candidates = new List<string>();
        foreach (var pr in json.RootElement.EnumerateArray())
        {
            var created = pr.TryGetProperty("created_at", out var data) && data.TryGetDateTimeOffset(out var time) ? time : default;
            var branch = pr.TryGetProperty("head", out var head) && head.TryGetProperty("ref", out var name) ? name.GetString() : null;
            var url = pr.TryGetProperty("html_url", out var address) ? address.GetString() : null;
            if (created >= since && branch is not null && branch.StartsWith("copilot/", StringComparison.Ordinal) && url is not null && !skip.Contains(url))
                candidates.Add(url);
        }
        // Przy kilku kandydatach nie da się ustalić, który należy do tego workera: lepiej zgłosić brak niż pomylić pull requesty.
        return candidates.Count == 1 ? candidates[0] : null;
    }

    public async Task<StatusChecks> StatusChecksAsync(CloudRepository repo, string prUrl, CancellationToken ct)
    {
        var number = PrNumber(prUrl);
        var pr = await _gh(["api", $"repos/{repo.FullName}/pulls/{number}", "--jq", ".head.sha"], ct);
        if (!pr.Ok || string.IsNullOrWhiteSpace(pr.Output))
            return ChecksError(pr, "pull request " + prUrl, "nie udało się odczytać pull requesta");

        var checks = await _gh(["api", $"repos/{repo.FullName}/commits/{pr.Output.Trim()}/check-runs"], ct);
        return checks.Ok ? EvaluateChecks(checks.Output) : ChecksError(checks, "check-runs", "nie udało się odczytać checków");
    }

    // Trwały błąd (brak PR, brak logowania) kończy bramkę; chwilowy (5xx, sieć, limit zapytań) pozwala odpytywać dalej.
    private static StatusChecks ChecksError(CommandResult result, string subject, string prefix) =>
        IsPermanentError(result)
            ? new StatusChecks(true, false, $"{prefix}: {DescribeError(result, subject)}")
            : new StatusChecks(false, false, $"{prefix} (chwilowy błąd GitHub, ponawiam): {DescribeError(result, subject)}", Unavailable: true);

    public async Task<string> DiffAsync(CloudRepository repo, string prUrl, CancellationToken ct)
    {
        var result = await ReadWithRetriesAsync(["api", $"repos/{repo.FullName}/pulls/{PrNumber(prUrl)}", "-H", "Accept: application/vnd.github.diff"], "pull request " + prUrl, ct);
        return result.Output.Length <= _maxDiffChars
            ? result.Output
            : result.Output[.._maxDiffChars] + $"\n… obcięto diff ({result.Output.Length - _maxDiffChars} znaków)";
    }

    public async Task<IReadOnlyList<string>> FilesAsync(CloudRepository repo, string prUrl, CancellationToken ct)
    {
        var result = await ReadWithRetriesAsync(
            ["api", $"repos/{repo.FullName}/pulls/{PrNumber(prUrl)}/files", "--paginate", "--jq", ".[] | .filename, (.previous_filename // empty)"],
            "pliki pull requesta " + prUrl, ct);
        return [.. result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
    }

    private async Task<CommandResult> ReadWithRetriesAsync(IReadOnlyList<string> arguments, string subject, CancellationToken ct)
    {
        CommandResult result = default!;
        for (var attempt = 1; attempt <= _attempts; attempt++)
        {
            result = await _gh(arguments, ct);
            if (result.Ok)
                return result;
            if (IsPermanentError(result))
                throw new InvalidOperationException($"nie udało się odczytać z GitHub: {DescribeError(result, subject)}");
            if (attempt < _attempts)
                await Task.Delay(_retryDelay, ct);
        }
        throw new GitHubReadException($"{DescribeError(result, subject)} (po {_attempts} próbach)");
    }

    // Klasyfikacja po kodzie HTTP z komunikatu gh, nie po gołym podciągu: limit czasu (kod 124) dopisuje do stderr URL z numerem PR albo SHA.
    private static bool IsPermanentError(CommandResult result) =>
        result.ExitCode == 127 || (result.ExitCode != 124 && (IsNotFound(result) || IsNotLoggedIn(result)));

    private static bool IsNotFound(CommandResult result) =>
        result.ExitCode != 124 && (Http404.IsMatch(result.Combined) || result.Combined.Contains("Not Found", StringComparison.OrdinalIgnoreCase));

    private static bool IsNotLoggedIn(CommandResult result) =>
        result.ExitCode != 124 && (Http401.IsMatch(result.Combined) || result.Combined.Contains("gh auth login", StringComparison.OrdinalIgnoreCase)
            || result.Combined.Contains("Bad credentials", StringComparison.OrdinalIgnoreCase));

    private static readonly Regex Http404 = new(@"\bHTTP 404\b", RegexOptions.CultureInvariant);
    private static readonly Regex Http401 = new(@"\bHTTP 401\b", RegexOptions.CultureInvariant);

    public static StatusChecks EvaluateChecks(string json)
    {
        using var document = ParseJson(json);
        if (document is null || !document.RootElement.TryGetProperty("check_runs", out var list) || list.GetArrayLength() == 0)
            return new StatusChecks(false, false, "brak checków (jeszcze nie zarejestrowane)");

        var inProgress = 0;
        var green = 0;
        var red = new List<string>();
        foreach (var check in list.EnumerateArray())
        {
            var name = check.TryGetProperty("name", out var n) ? n.GetString() : "?";
            var status = check.TryGetProperty("status", out var s) ? s.GetString() : null;
            var conclusion = check.TryGetProperty("conclusion", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
            if (status != "completed")
                inProgress++;
            else if (conclusion is "success" or "neutral" or "skipped")
                green++;
            else
                red.Add($"{name}: {conclusion ?? "brak wyniku"}");
        }

        var combined = list.GetArrayLength();
        var description = $"{green} z {combined} zielone" + (inProgress > 0 ? $", {inProgress} w toku" : "") + (red.Count > 0 ? $"; {string.Join("; ", red)}" : "");
        return new StatusChecks(inProgress == 0, inProgress == 0 && red.Count == 0, description);
    }

    public static string PrNumber(string prUrl) =>
        prUrl.TrimEnd('/').Split('/')[^1] is var number && int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out _)
            ? number
            : throw new FormatException($"nie rozpoznano numeru pull requesta w „{prUrl}”");

    internal static string DescribeError(CommandResult result, string subject)
    {
        var text = result.Combined;
        if (result.ExitCode == 127)
            return text;
        if (IsNotFound(result))
            return $"{subject} nie istnieje albo konto zalogowane w gh nie ma do niego dostępu (GitHub zwrócił 404)";
        if (IsNotLoggedIn(result))
            return "GitHub CLI nie jest zalogowane (albo token wygasł): uruchom gh auth login";
        var first = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? $"kod {result.ExitCode}";
        return $"odczyt {subject} nie powiódł się: {first}";
    }

    private static JsonDocument? ParseJson(string text)
    {
        try
        {
            return JsonDocument.Parse(text);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task<CommandResult> RunGh(IReadOnlyList<string> arguments, CancellationToken ct)
    {
        try
        {
            return await ProcessRunner.RunAsync("gh", arguments, TimeSpan.FromSeconds(60), ct);
        }
        catch (Win32Exception)
        {
            return new CommandResult(127, "", "nie znaleziono GitHub CLI (gh): zainstaluj je i zaloguj się poleceniem gh auth login");
        }
    }
}

/// <summary>Sesja chmurowa Copilot SDK (<c>CreateSessionOptions.Cloud</c>), opakowana w interfejs, który da się podmienić w testach.</summary>
public sealed class SdkCloudSession(CopilotSession session, TimeSpan turnLimit, IDisposable? log = null) : ICloudSession
{
    public string Id => session.SessionId;

    public static bool IsStartFromProducer(SessionStartEvent evt, string producer) =>
        string.Equals(evt.Data?.Producer, producer, StringComparison.OrdinalIgnoreCase);

    public async Task WaitForStartAsync(string producer, TimeSpan limit, CancellationToken ct)
    {
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = session.On<SessionStartEvent>(evt =>
        {
            if (IsStartFromProducer(evt, producer))
                start.TrySetResult();
        });

        // session.start mogło przyjść, zanim podpięliśmy nasłuch
        foreach (var evt in await session.GetEventsAsync(ct))
        {
            if (evt is SessionStartEvent s && IsStartFromProducer(s, producer))
                start.TrySetResult();
        }
        await start.Task.WaitAsync(limit, ct);
    }

    public async Task<string?> SendAsync(string prompt, CancellationToken ct)
    {
        var text = new StringBuilder();
        void AppendFragment(string? fragment)
        {
            if (!string.IsNullOrEmpty(fragment))
                lock (text)
                    text.AppendLine(fragment);
        }

        using var responses = session.On<AssistantMessageEvent>(z => AppendFragment(z.Data?.Content));
        using var tools = session.On<ToolExecutionCompleteEvent>(z => AppendFragment(z.Data?.Result?.Content));
        var final = await session.SendAndWaitAsync(prompt, turnLimit, ct);
        AppendFragment(final?.Data?.Content);
        lock (text)
            return text.ToString();
    }

    public ValueTask DisposeAsync()
    {
        log?.Dispose();
        return session.DisposeAsync();
    }
}

public sealed class SdkCloudSessionFactory(CopilotClient client, AppOptions appOptions, TimeSpan turnLimit, string eventsDirectory) : ICloudSessionFactory
{
    public async Task<ICloudSession> CreateAsync(CloudRepository repo, Worker worker, CancellationToken ct)
    {
        var options = new CreateSessionOptions
        {
            Model = appOptions.Model.Name,
            EnableConfigDiscovery = false,
            Cloud = new CloudSessionOptions
            {
                Repository = new CloudSessionRepository { Owner = repo.Owner, Name = repo.Name, Branch = repo.Branch },
            },
            Permissions = new SessionPermissionOptions { OnRequest = CloudPolicy.OnRequest(worker.Service) },
        };
        var session = await client.CreateSessionAsync(options, ct);
        var log = SessionEventLog.Attach(session, eventsDirectory);
        log.EventReceived += evt =>
        {
            worker.Touch();
            if (evt is ToolExecutionStartEvent start)
                worker.Report($"zdalny worker: narzędzie {start.Data.ToolName}");
            else if (evt is SessionErrorEvent error)
                worker.Report($"błąd sesji chmurowej: {error.Data.Message}");
        };
        return new SdkCloudSession(session, turnLimit, log);
    }
}
