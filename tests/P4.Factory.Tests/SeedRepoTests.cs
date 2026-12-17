using AzureClub.P4.Factory;
using AzureClub.Shared;

namespace AzureClub.P4.Factory.Tests;

public sealed class SeedRepoTests : IDisposable
{
    private readonly string _directory = Path.Combine(Repo.Out("p4", "testy"), "seed-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            foreach (var file in Directory.EnumerateFiles(_directory, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public async Task Bundle_contains_four_services_on_main_branch_without_build_artifacts()
    {
        var result = await SeedRepo.CreateAsync(Repo.Data("repo-sklep"), _directory);
        var clone = Path.Combine(_directory, "klon");

        var cloning = await ProcessRunner.RunAsync("git", ["clone", "--quiet", result.Bundle, clone], TimeSpan.FromSeconds(60));
        cloning.Ok.ShouldBeTrue(cloning.Combined);

        foreach (var service in new[] { "catalog", "cart", "orders", "payments" })
            Directory.Exists(Path.Combine(clone, "services", service)).ShouldBeTrue(service);
        Directory.EnumerateDirectories(clone, "obj", SearchOption.AllDirectories).ShouldBeEmpty();
        Directory.EnumerateDirectories(clone, "bin", SearchOption.AllDirectories).ShouldBeEmpty();
        var branch = await ProcessRunner.RunAsync("git", ["branch", "--show-current"], TimeSpan.FromSeconds(30), workingDirectory: clone);
        branch.Output.ShouldBe("main");
    }

    [Fact]
    public async Task Same_source_state_gives_same_commit()
    {
        var first = await SeedRepo.CreateAsync(Repo.Data("repo-sklep"), _directory);
        var second = await SeedRepo.CreateAsync(Repo.Data("repo-sklep"), _directory);

        second.Commit.ShouldBe(first.Commit);
        first.Commit.Length.ShouldBe(40);
    }

    [Fact]
    public async Task Missing_source_is_readable_error()
    {
        var error = await Should.ThrowAsync<DirectoryNotFoundException>(() => SeedRepo.CreateAsync(Path.Combine(_directory, "nie-ma"), _directory));

        error.Message.ShouldContain("generator");
    }
}
