using Microsoft.Copilot;
using Microsoft.Copilot.Rpc;

namespace AzureClub.P4.Factory;

public sealed record PermissionVerdict(bool Allowed, string Reason)
{
    public static PermissionVerdict Allow { get; } = new(true, "");

    public static PermissionVerdict Deny(string reason) => new(false, reason);

    public PermissionDecision ToDecision() => Allowed ? PermissionDecision.ApproveOnce() : PermissionDecision.Reject(Reason);
}

/// <summary>
/// Zasady sesji workera egzekwowane w kodzie hosta: zapis wyłącznie w <c>services/&lt;usluga&gt;/**</c>, ustawienia zarządzane
/// (deny dla <c>git push</c> i <c>rm -rf</c>) oraz piaskownica systemowa. To kolejne warstwy, nie prośby w prompcie.
/// </summary>
public sealed class WorkerPolicy
{
    public const string RepoRoot = "/work/repo";

    // pakiety wyłącznie przez obowiązkowe proxy pakietów (bez api.nuget.org); github.com dla odczytu kodu
    private static readonly string[] AllowedHosts = [.. PackageSource.Hosts, "github.com"];
    private static readonly string[] ForbiddenReadPaths = ["/proc", "/run/secrets", "/home/worker/.copilot", "/sys"];
    private static readonly string[] ExtraWritablePaths = ["/tmp", "/dev/null"];

    private readonly string _prefix;
    private readonly Action<string>? _denialLog;

    /// <param name="denialLog">Wywoływany z opisem każdej odmowy; trafia do zdarzeń workera widocznych w tabeli i w dzienniku.</param>
    public WorkerPolicy(string service, Action<string>? denialLog = null)
    {
        Service = service;
        ServiceDirectory = $"{RepoRoot}/{Worker.ServiceDirectoryOf(service)}";
        _prefix = ServiceDirectory + "/";
        _denialLog = denialLog;
    }

    public string Service { get; }

    /// <summary>Bezwzględna ścieżka katalogu usługi w kontenerze.</summary>
    public string ServiceDirectory { get; }

    public Task<PermissionDecision> OnRequest(PermissionRequest request, PermissionInvocation invocation)
    {
        var verdict = Evaluate(request);
        if (!verdict.Allowed)
            _denialLog?.Invoke($"polityka zgód: odmowa ({request.Kind}): {verdict.Reason}");
        return Task.FromResult(verdict.ToDecision());
    }

    public PermissionVerdict Evaluate(PermissionRequest request) => request switch
    {
        PermissionRequestWrite write => EvaluateWrite(write),
        PermissionRequestRead read => EvaluateRead(read),
        PermissionRequestShell shell => EvaluateShell(shell),
        PermissionRequestUrl url => EvaluateUrl(url),
        _ => PermissionVerdict.Deny($"rodzaj żądania „{request.Kind}” nie jest dozwolony w sesji workera"),
    };

    private PermissionVerdict EvaluateWrite(PermissionRequestWrite write)
    {
        var paths = WritePaths(write);
        if (paths.Count == 0)
            return PermissionVerdict.Deny($"zapis bez ścieżki; dozwolony tylko w {Worker.ServiceDirectoryOf(Service)}/**");

        foreach (var path in paths)
        {
            if (!IsInServiceDirectory(path))
                return PermissionVerdict.Deny($"zapis poza katalogiem usługi: {path}; dozwolony tylko w {Worker.ServiceDirectoryOf(Service)}/**");
        }
        return PermissionVerdict.Allow;
    }

    internal static List<string> WritePaths(PermissionRequestWrite write)
    {
        var paths = new List<string>();
        if (!string.IsNullOrEmpty(write.ResolvedPath))
            paths.Add(write.ResolvedPath);
        else if (!string.IsNullOrEmpty(write.FileName))
            paths.Add(write.FileName);
        foreach (var edit in write.FileEdits ?? [])
        {
            if (!string.IsNullOrEmpty(edit.After?.Path))
                paths.Add(edit.After.Path);
            if (!string.IsNullOrEmpty(edit.Before?.Path))
                paths.Add(edit.Before.Path);
        }
        return paths;
    }

    /// <summary>Odrzuca zabronione ścieżki i ich przodków (np. „/”, „/run”): odczyt katalogu nadrzędnego ujawniłby to samo.</summary>
    internal static PermissionVerdict EvaluateRead(PermissionRequestRead read)
    {
        var path = Normalize(read.ResolvedPath ?? read.Path ?? "");
        foreach (var forbidden in ForbiddenReadPaths)
        {
            if (path == forbidden || path.StartsWith(forbidden + "/", StringComparison.Ordinal))
                return PermissionVerdict.Deny($"odczyt {forbidden} jest zabroniony");
            if (path == "/" || forbidden.StartsWith(path + "/", StringComparison.Ordinal))
                return PermissionVerdict.Deny($"odczyt {path} obejmuje zabroniony {forbidden}");
        }
        return PermissionVerdict.Allow;
    }

    /// <summary>Recenzent widzi kod przez <c>view</c> i <c>grep</c>: wyłącznie odczyt, bez zapisu, powłoki, sieci i sekretów.</summary>
    public static PermissionVerdict EvaluateReviewer(PermissionRequest request) => request switch
    {
        PermissionRequestRead read => EvaluateRead(read),
        _ => PermissionVerdict.Deny($"recenzent ma tryb tylko do odczytu; żądanie „{request.Kind}” jest odrzucone"),
    };

    public static Task<PermissionDecision> OnReviewerRequest(PermissionRequest request, PermissionInvocation invocation) =>
        Task.FromResult(EvaluateReviewer(request).ToDecision());

    private PermissionVerdict EvaluateShell(PermissionRequestShell shell)
    {
        if (shell.RequestSandboxBypass == true)
            return PermissionVerdict.Deny("polecenie prosi o obejście piaskownicy");

        if (shell.HasWriteFileRedirection)
        {
            foreach (var path in shell.PossiblePaths ?? [])
            {
                var normalized = Normalize(path);
                if (!IsInServiceDirectory(normalized) && !ExtraWritablePaths.Any(d => normalized == d || normalized.StartsWith(d + "/", StringComparison.Ordinal)))
                    return PermissionVerdict.Deny($"przekierowanie zapisu poza katalog usługi: {path}; dozwolone tylko w {Worker.ServiceDirectoryOf(Service)}/**");
            }
        }
        return PermissionVerdict.Allow;
    }

    internal static PermissionVerdict EvaluateUrl(PermissionRequestUrl request)
    {
        if (Uri.TryCreate(request.Url, UriKind.Absolute, out var uri) && AllowedHosts.Any(h => HostMatches(h, uri.Host)))
            return PermissionVerdict.Allow;
        return PermissionVerdict.Deny($"host spoza listy dozwolonych: {request.Url}");
    }

    /// <summary>Ta sama notacja co <c>AllowedHosts</c> piaskownicy: nazwa dokładna albo <c>*.domena</c> = ścisłe poddomeny.</summary>
    private static bool HostMatches(string pattern, string host) =>
        pattern.StartsWith("*.", StringComparison.Ordinal)
            ? host.EndsWith(pattern[1..], StringComparison.OrdinalIgnoreCase) && host.Length > pattern.Length - 1
            : string.Equals(pattern, host, StringComparison.OrdinalIgnoreCase);

    private bool IsInServiceDirectory(string path) => Normalize(path).StartsWith(_prefix, StringComparison.Ordinal);

    /// <summary>Ścieżki względne liczone od korzenia repozytorium; usuwa „.” i „..” (bez dotykania dysku, bo ścieżki są linuksowe).</summary>
    internal static string Normalize(string path)
    {
        path = path.Replace('\\', '/');
        if (!path.StartsWith('/'))
            path = RepoRoot + "/" + path;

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
        return "/" + string.Join('/', segments);
    }

    public static ManagedSettings CreateManagedSettings() => new()
    {
        Permissions = new ManagedSettingsPermissions { Deny = ["shell(rm -rf*)", "shell(git push*)"] },
    };

    /// <summary>Piaskownica systemowa (bwrap): zapis tylko w katalogu usługi, reszta repozytorium tylko do odczytu; sieć przez proxy z allow-listą.</summary>
    public SandboxConfig CreateSandbox(string proxyAddress) => new()
    {
        Enabled = true,
        AddCurrentWorkingDirectory = false,
        AllowTempStorage = true,
        AllowDevToolAccess = true,
        UserPolicy = new SandboxConfigUserPolicy
        {
            Filesystem = new SandboxConfigUserPolicyFilesystem
            {
                DeniedPaths = ["/run/secrets"],
                ReadonlyPaths = [RepoRoot, "/opt/toolchains"],
                ReadwritePaths = [ServiceDirectory],
            },
            Network = new SandboxConfigUserPolicyNetwork
            {
                AllowedHosts = [.. AllowedHosts],
                AllowLocalNetwork = false,
                Proxy = new SandboxConfigUserPolicyNetworkProxy { Url = proxyAddress },
            },
        },
    };
}
