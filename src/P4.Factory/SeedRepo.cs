namespace AzureClub.P4.Factory;

public sealed record SeedResult(string Bundle, string Commit);

/// <summary>
/// Lokalne repozytorium demonstracyjne jako git bundle: kopia <c>dane/repo-sklep</c> bez artefaktów budowania, jeden commit
/// o stałym autorze i dacie (ten sam stan źródła daje ten sam commit). Worker klonuje bundle, więc nie potrzebuje GitHuba.
/// </summary>
public static class SeedRepo
{
    private static readonly string[] Skipped = ["bin", "obj", ".git", "TestResults", ".vs"];

    private static readonly IReadOnlyDictionary<string, string?> GitEnvironment = new Dictionary<string, string?>
    {
        ["GIT_AUTHOR_NAME"] = "Fabryka poprawek",
        ["GIT_AUTHOR_EMAIL"] = "fabryka@contoso.example",
        ["GIT_COMMITTER_NAME"] = "Fabryka poprawek",
        ["GIT_COMMITTER_EMAIL"] = "fabryka@contoso.example",
        ["GIT_AUTHOR_DATE"] = "2026-01-05T10:00:00+00:00",
        ["GIT_COMMITTER_DATE"] = "2026-01-05T10:00:00+00:00",
    };

    public static async Task<SeedResult> CreateAsync(string source, string directory, CancellationToken ct = default)
    {
        if (!Directory.Exists(source))
            throw new DirectoryNotFoundException($"brak repozytorium demonstracyjnego w {source}; uruchom generator: dotnet run --project dane/Generator -- --repo-sklep");

        var copy = Path.Combine(directory, "repo");
        var bundle = Path.Combine(directory, "repo.bundle");
        DeleteDirectory(copy);
        if (File.Exists(bundle))
            File.Delete(bundle);
        Directory.CreateDirectory(directory);
        Copy(new DirectoryInfo(source), new DirectoryInfo(copy));

        await Git(copy, ct, "init", "--quiet", "-b", "main");
        await Git(copy, ct, "-c", "core.autocrlf=false", "add", "-A");
        await Git(copy, ct, "-c", "core.autocrlf=false", "-c", "commit.gpgsign=false", "commit", "--quiet", "-m", "Repozytorium demonstracyjne contoso-sklep");
        var commit = (await Git(copy, ct, "rev-parse", "HEAD")).Output.Trim();
        await Git(copy, ct, "bundle", "create", "--quiet", bundle, "--all");
        return new SeedResult(bundle, commit);
    }

    private static async Task<CommandResult> Git(string directory, CancellationToken ct, params string[] arguments)
    {
        var result = await ProcessRunner.RunAsync("git", arguments, TimeSpan.FromMinutes(2), ct, directory, GitEnvironment);
        return result.Ok ? result : throw new InvalidOperationException($"git {string.Join(' ', arguments)} zakończył się kodem {result.ExitCode}: {result.Combined}");
    }

    private static void Copy(DirectoryInfo source, DirectoryInfo target)
    {
        target.Create();
        foreach (var file in source.EnumerateFiles())
            file.CopyTo(Path.Combine(target.FullName, file.Name), overwrite: true);
        foreach (var subdirectory in source.EnumerateDirectories().Where(d => !Skipped.Contains(d.Name, StringComparer.OrdinalIgnoreCase)))
            Copy(subdirectory, new DirectoryInfo(Path.Combine(target.FullName, subdirectory.Name)));
    }

    private static void DeleteDirectory(string directory)
    {
        if (!Directory.Exists(directory))
            return;
        // pliki w .git są tylko do odczytu
        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(directory, recursive: true);
    }
}
