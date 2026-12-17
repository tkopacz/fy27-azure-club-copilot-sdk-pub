using System.Text;

namespace AzureClub.P4.Factory;

/// <summary>
/// Bramki kontenerowego workera wykonywane przez host przez <c>podman exec</c>: testy (z kontrolą, co zmieniono), diff i werdykt
/// recenzji oraz łatka. Wynik bramki zależy od tego, co host zmierzył, a nie od tego, co zadeklarował model.
/// </summary>
public static class ContainerGates
{
    private const string RepoRoot = WorkerPolicy.RepoRoot;
    private static readonly TimeSpan TestsTimeout = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan GitTimeout = TimeSpan.FromMinutes(2);

    public static async Task<GateResult> RunTestsAsync(IPodman podman, Worker worker, CancellationToken ct)
    {
        var container = ContainerArguments.WorkerName(worker.Id);
        var servicePrefix = Worker.ServiceDirectoryOf(worker.Service) + "/";
        var testsPrefix = servicePrefix + "tests/";

        // Testy wykonują kod workera (poza piaskownicą Copilota), więc listę zmian czytamy dopiero po nich.
        var tests = await podman.RunAsync(
            ContainerArguments.Exec(container, $"{RepoRoot}/{Worker.ServiceDirectoryOf(worker.Service)}",
                ContainerArguments.InSeparatePidNamespace("dotnet", "test", "-nologo", "-v", "q")), TestsTimeout, ct);
        var testResults = TestResults.Parse(tests.ExitCode, tests.Combined);

        var status = await Git(podman, container, ct, "status", "--porcelain", "-uall");
        var files = ChangedFiles(status.Output);
        worker.SetChangedFiles(files);

        var problems = new List<string>();
        if (files.Count == 0)
            problems.Add("worker nie wprowadził żadnych zmian w repozytorium");
        var outside = files.Where(p => !p.StartsWith(servicePrefix, StringComparison.Ordinal)).ToList();
        if (outside.Count > 0)
            problems.Add($"zmiany poza katalogiem usługi {servicePrefix}: {string.Join(", ", outside)}");
        if (files.Count > 0 && !files.Any(p => p.StartsWith(testsPrefix, StringComparison.Ordinal)))
            problems.Add($"brak nowego ani zmienionego testu w {testsPrefix}: zmiana bez testu integracyjnego jest niepełna");
        if (!testResults.Ok)
            problems.Add($"testy: {testResults.Summary}");

        return problems.Count == 0
            ? new GateResult(true, $"testy: {testResults.Summary}; zmienione pliki: {files.Count}")
            : new GateResult(false, string.Join("; ", problems) + (testResults.Ok ? $" (testy: {testResults.Summary})" : ""));
    }

    /// <summary>Ścieżki z wyniku <c>git status --porcelain</c>; przy zmianie nazwy obie, bez cudzysłowów.</summary>
    public static IReadOnlyList<string> ChangedFiles(string porcelain)
    {
        var result = new List<string>();
        foreach (var line in porcelain.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var text = line.TrimEnd('\r');
            if (text.Length < 4)
                continue;
            foreach (var path in text[3..].Split(" -> "))
                result.Add(path.Trim().Trim('"'));
        }
        return result;
    }

    /// <summary>Jeden commit na gałęzi zadania (<c>reset --soft main</c>) i łatka <c>git format-patch</c> skopiowana z kontenera do <paramref name="outDirectory"/>. Bez push.</summary>
    public static async Task<string> PatchAsync(IPodman podman, Worker worker, string outDirectory, CancellationToken ct)
    {
        var container = ContainerArguments.WorkerName(worker.Id);
        Require(await Git(podman, container, ct, "reset", "--soft", "main"), "git reset --soft main");
        // Tylko katalog usługi: ewentualne zmiany poza nim nie trafiają do łatki.
        Require(await Git(podman, container, ct, "add", "-A", "--", Worker.ServiceDirectoryOf(worker.Service)), "git add -A");
        Require(await Git(podman, container, ct, "commit", "-q", "-m", CommitMessage(worker)), "git commit");

        var fileInContainer = $"/tmp/{worker.Service}.patch";
        Require(await podman.RunAsync(
            ContainerArguments.Exec(container, RepoRoot, "sh", "-c", $"git format-patch --stdout main..HEAD > {fileInContainer}"), GitTimeout, ct), "git format-patch");

        Directory.CreateDirectory(outDirectory);
        var path = Path.Combine(outDirectory, $"{worker.Service}.patch");
        Require(await podman.RunAsync(["cp", $"{container}:{fileInContainer}", path], GitTimeout, ct), "podman cp łatki");
        return path;
    }

    private static string CommitMessage(Worker worker)
    {
        var firstLine = worker.Assignment.Split('\n', 2)[0].Trim();
        if (firstLine.Length > 72)
            firstLine = firstLine[..72].TrimEnd() + "…";
        return $"Fabryka poprawek ({worker.Service}): {firstLine}";
    }

    /// <summary>Diff zmian względem <c>main</c> (z nowymi plikami) dla recenzenta, obcięty do <paramref name="maxChars"/>.</summary>
    public static async Task<string> DiffAsync(IPodman podman, Worker worker, int maxChars, CancellationToken ct)
    {
        var container = ContainerArguments.WorkerName(worker.Id);
        Require(await Git(podman, container, ct, "add", "-A"), "git add -A");
        var diff = Require(await Git(podman, container, ct, "diff", "--cached", "main"), "git diff --cached main");
        var text = diff.Output;
        return text.Length <= maxChars
            ? text
            : text[..maxChars] + $"\n… (obcięto diff: pokazano {maxChars} z {text.Length} znaków; resztę sprawdź narzędziami view i grep)";
    }

    public static string ReviewPrompt(string template, Worker worker, string diff) => template
        .Replace("{{usluga}}", worker.Service, StringComparison.Ordinal)
        .Replace("{{zadanie}}", worker.Assignment, StringComparison.Ordinal)
        .Replace("{{pliki}}", string.Join(", ", worker.ChangedFiles), StringComparison.Ordinal)
        .Replace("{{diff}}", diff, StringComparison.Ordinal);

    public static IReadOnlyList<string> Validate(ReviewVerdict verdict)
    {
        var errors = new List<string>();
        var value = verdict.Verdict?.Trim().ToLowerInvariant();
        if (value is not (ReviewVerdict.Ok or ReviewVerdict.WithComments))
            errors.Add($"werdykt musi być „ok” albo „uwagi”, otrzymano „{verdict.Verdict}”");
        else if (value == ReviewVerdict.WithComments && (verdict.Comments is null || verdict.Comments.Count == 0))
            errors.Add("werdykt „uwagi” wymaga co najmniej jednej uwagi w polu uwagi");
        return errors;
    }

    public static GateResult EvaluateReview(ReviewVerdict verdict)
    {
        var ok = string.Equals(verdict.Verdict?.Trim(), ReviewVerdict.Ok, StringComparison.OrdinalIgnoreCase);
        var summary = new StringBuilder($"werdykt recenzenta: {verdict.Verdict}");
        if (!ok)
        {
            foreach (var comment in verdict.Comments ?? [])
                summary.Append("\n- ").Append(comment);
        }
        return new GateResult(ok, summary.ToString(), verdict);
    }

    private static Task<CommandResult> Git(IPodman podman, string container, CancellationToken ct, params string[] arguments) =>
        podman.RunAsync(ContainerArguments.Exec(container, RepoRoot, ["git", .. arguments]), GitTimeout, ct);

    private static CommandResult Require(CommandResult result, string description) =>
        result.Ok ? result : throw new InvalidOperationException($"{description} zakończyło się kodem {result.ExitCode}: {Masking.Mask(result.Combined)}");
}
