using AzureClub.P4.Factory;
using AzureClub.Shared;

namespace AzureClub.P4.Factory.Tests;

public sealed class ContainerGatesTests
{
    private const string GreenTests = "Passed!  - Failed:     0, Passed:     6, Skipped:     0, Total:     6, Duration: 2 s - Catalog.Api.Tests.dll (net10.0)";
    private const string RedTests = "Failed!  - Failed:     1, Passed:     5, Skipped:     0, Total:     6, Duration: 2 s - Catalog.Api.Tests.dll (net10.0)\nFailed Naglowki_sa_ustawione [12 ms]";
    private const string ValidChanges =
        " M services/catalog/src/Catalog.Api/Program.cs\n?? services/catalog/src/Catalog.Api/NaglowkiBezpieczenstwa.cs\n?? services/catalog/tests/Catalog.Api.Tests/NaglowkiTests.cs\n";

    private static Worker NewWorker() => new("ab12", "catalog", "dodaj nagłówki", "kontener");

    [Fact]
    public async Task Green_tests_and_changes_only_in_service_with_test_pass_gate()
    {
        var podman = new FakePodman()
            .Respond("status --porcelain", 0, ValidChanges)
            .Respond("dotnet test", 0, GreenTests);
        var worker = NewWorker();

        var result = await ContainerGates.RunTestsAsync(podman, worker, CancellationToken.None);

        result.Ok.ShouldBeTrue(result.Summary);
        result.Summary.ShouldContain("przeszło 6");
        worker.ChangedFiles.ShouldContain("services/catalog/tests/Catalog.Api.Tests/NaglowkiTests.cs");
        podman.Commands.ShouldContain(p => p.EndsWith("-w /work/repo/services/catalog w-ab12 unshare --user --map-root-user --pid --fork --mount-proc dotnet test -nologo -v q"),
            "kod testów workera ma działać w osobnej przestrzeni procesów, bez dostępu do /proc/1/environ runtime");
    }

    [Fact]
    public async Task Change_list_is_read_after_tests_because_worker_tests_may_write_outside_service()
    {
        var podman = new FakePodman()
            .Respond("status --porcelain", 0, ValidChanges)
            .Respond("dotnet test", 0, GreenTests);

        await ContainerGates.RunTestsAsync(podman, NewWorker(), CancellationToken.None);

        var commands = podman.Commands;
        commands.ToList().FindIndex(p => p.Contains("dotnet test")).ShouldBeLessThan(commands.ToList().FindIndex(p => p.Contains("status --porcelain")));
    }

    [Fact]
    public async Task Host_commands_in_container_get_no_tokens_or_git_hooks()
    {
        var podman = new FakePodman()
            .Respond("status --porcelain", 0, ValidChanges)
            .Respond("dotnet test", 0, GreenTests);
        var directory = Path.Combine(Repo.Out("p4", "testy"), "latka-env");

        await ContainerGates.RunTestsAsync(podman, NewWorker(), CancellationToken.None);
        await ContainerGates.DiffAsync(podman, NewWorker(), 1000, CancellationToken.None);
        await ContainerGates.PatchAsync(podman, NewWorker(), directory, CancellationToken.None);

        var executed = podman.Commands.Where(p => p.StartsWith("exec ")).ToList();
        executed.Count.ShouldBeGreaterThan(5);
        executed.ShouldAllBe(p => p.Contains("-e COPILOT_SDK_AUTH_TOKEN= ") && p.Contains("-e COPILOT_CONNECTION_TOKEN= ")
            && p.Contains("GIT_CONFIG_KEY_0=core.hooksPath") && p.Contains("GIT_CONFIG_VALUE_0=/dev/null"));
    }

    [Fact]
    public async Task Green_tests_without_any_change_in_tests_directory_do_not_close_task()
    {
        var podman = new FakePodman()
            .Respond("status --porcelain", 0, " M services/catalog/src/Catalog.Api/Program.cs\n")
            .Respond("dotnet test", 0, GreenTests);

        var result = await ContainerGates.RunTestsAsync(podman, NewWorker(), CancellationToken.None);

        result.Ok.ShouldBeFalse();
        result.Summary.ShouldContain("services/catalog/tests");
    }

    [Fact]
    public async Task Change_outside_service_directory_is_detected_even_when_tests_pass()
    {
        var podman = new FakePodman()
            .Respond("status --porcelain", 0, ValidChanges + " M services/cart/src/Cart.Api/Program.cs\n?? README.md\n")
            .Respond("dotnet test", 0, GreenTests);

        var result = await ContainerGates.RunTestsAsync(podman, NewWorker(), CancellationToken.None);

        result.Ok.ShouldBeFalse();
        result.Summary.ShouldContain("services/cart/src/Cart.Api/Program.cs");
        result.Summary.ShouldContain("README.md");
    }

    [Fact]
    public async Task Red_tests_fail_gate_with_test_name()
    {
        var podman = new FakePodman()
            .Respond("status --porcelain", 0, ValidChanges)
            .Respond("dotnet test", 1, RedTests);

        var result = await ContainerGates.RunTestsAsync(podman, NewWorker(), CancellationToken.None);

        result.Ok.ShouldBeFalse();
        result.Summary.ShouldContain("niezaliczone 1");
        result.Summary.ShouldContain("Naglowki_sa_ustawione");
    }

    [Fact]
    public async Task No_changes_at_all_fails_the_gate()
    {
        var podman = new FakePodman()
            .Respond("status --porcelain", 0, "")
            .Respond("dotnet test", 0, GreenTests);

        var result = await ContainerGates.RunTestsAsync(podman, NewWorker(), CancellationToken.None);

        result.Ok.ShouldBeFalse();
        result.Summary.ShouldContain("żadnych zmian");
    }

    [Fact]
    public void Change_list_recognizes_renames_and_quotes()
    {
        var files = ContainerGates.ChangedFiles(
            "R  services/catalog/a.cs -> services/catalog/b.cs\n?? \"services/catalog/ze spacja.cs\"\n D services/catalog/c.cs\n");

        files.ShouldBe(["services/catalog/a.cs", "services/catalog/b.cs", "services/catalog/ze spacja.cs", "services/catalog/c.cs"]);
    }

    [Fact]
    public async Task Patch_is_one_commit_on_task_branch_copied_from_container_to_out()
    {
        var podman = new FakePodman();
        var directory = Path.Combine(Repo.Out("p4", "testy"), "latka");

        var path = await ContainerGates.PatchAsync(podman, NewWorker(), directory, CancellationToken.None);

        path.ShouldBe(Path.Combine(directory, "catalog.patch"));
        var commands = podman.Commands;
        commands[0].ShouldEndWith("-w /work/repo w-ab12 git reset --soft main");
        commands[1].ShouldEndWith("-w /work/repo w-ab12 git add -A -- services/catalog");
        commands[2].ShouldContain("-w /work/repo w-ab12 git commit -q -m Fabryka poprawek (catalog): dodaj nagłówki");
        commands[3].ShouldContain("git format-patch --stdout main..HEAD > /tmp/catalog.patch");
        commands[4].ShouldBe($"cp w-ab12:/tmp/catalog.patch {path}");
        commands.ShouldNotContain(p => p.Contains("push"));
    }

    [Fact]
    public async Task Patch_creation_error_is_reported_with_command_text()
    {
        var podman = new FakePodman().Respond("git commit -q", 1, "", "nothing to commit");

        var error = await Should.ThrowAsync<InvalidOperationException>(
            () => ContainerGates.PatchAsync(podman, NewWorker(), Path.Combine(Repo.Out("p4", "testy"), "latka"), CancellationToken.None));

        error.Message.ShouldContain("git commit");
        error.Message.ShouldContain("nothing to commit");
    }

    [Fact]
    public async Task Reviewer_diff_is_truncated_to_limit_with_note()
    {
        var podman = new FakePodman().Respond("diff --cached main", 0, new string('x', 500));

        var diff = await ContainerGates.DiffAsync(podman, NewWorker(), 100, CancellationToken.None);

        diff.ShouldStartWith(new string('x', 100));
        diff.ShouldContain("obcięto");
        diff.Length.ShouldBeLessThan(300);
    }

    [Fact]
    public void Review_prompt_contains_service_order_files_and_diff()
    {
        var worker = NewWorker();
        worker.SetChangedFiles(["services/catalog/a.cs"]);

        var prompt = ContainerGates.ReviewPrompt("U: {{usluga}} Z: {{zadanie}} P: {{pliki}} D: {{diff}}", worker, "+linia");

        prompt.ShouldBe("U: catalog Z: dodaj nagłówki P: services/catalog/a.cs D: +linia");
    }

    [Theory]
    [InlineData("ok", 0, true)]
    [InlineData("uwagi", 1, true)]
    [InlineData("uwagi", 0, false)]
    [InlineData("zatwierdzone", 0, false)]
    public void Verdict_must_have_allowed_value_and_comments_when_not_ok(string verdict, int commentCount, bool valid)
    {
        var errors = ContainerGates.Validate(new ReviewVerdict(verdict, [.. Enumerable.Range(0, commentCount).Select(i => $"uwaga {i}")]));

        (errors.Count == 0).ShouldBe(valid, string.Join("; ", errors));
    }

    [Fact]
    public void Ok_verdict_closes_gate_but_comments_do_not()
    {
        ContainerGates.EvaluateReview(new ReviewVerdict("ok", [])).Ok.ShouldBeTrue();

        var result = ContainerGates.EvaluateReview(new ReviewVerdict("uwagi", ["Program.cs: brak HSTS", "brak testu"]));

        result.Ok.ShouldBeFalse();
        result.Summary.ShouldContain("Program.cs: brak HSTS");
        result.Summary.ShouldContain("brak testu");
        result.Verdict!.Verdict.ShouldBe("uwagi");
    }
}
