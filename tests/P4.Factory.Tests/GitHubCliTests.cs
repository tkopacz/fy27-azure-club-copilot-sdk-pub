using AzureClub.P4.Factory;
using Microsoft.Copilot;

namespace AzureClub.P4.Factory.Tests;

public sealed class GitHubCliTests
{
    private static readonly CloudRepository Repo = new("contoso", "contoso-sklep", "main");

    private static GitHubCli CreateGh(Func<string, CommandResult> response) =>
        new((arguments, _) => Task.FromResult(response(string.Join(' ', arguments))));

    [Fact]
    public async Task Nonexistent_repository_gives_readable_404_error()
    {
        var gh = CreateGh(_ => new CommandResult(1, "", "gh: Not Found (HTTP 404)"));

        var result = await gh.PreflightAsync(Repo, CancellationToken.None);

        result.Ok.ShouldBeFalse();
        result.Message.ShouldContain("contoso/contoso-sklep");
        result.Message.ShouldContain("nie istnieje albo konto zalogowane w gh nie ma do niego dostępu");
    }

    [Fact]
    public async Task Not_logged_in_to_gh_suggests_gh_auth_login()
    {
        var gh = CreateGh(_ => new CommandResult(4, "", "To get started with GitHub CLI, please run:  gh auth login"));

        var result = await gh.PreflightAsync(Repo, CancellationToken.None);

        result.Ok.ShouldBeFalse();
        result.Message.ShouldContain("gh auth login");
    }

    [Fact]
    public async Task Missing_write_permission_blocks_cloud_backend()
    {
        var gh = CreateGh(_ => new CommandResult(0, """{"archived":false,"permissions":{"push":false,"pull":true}}""", ""));

        var result = await gh.PreflightAsync(Repo, CancellationToken.None);

        result.Ok.ShouldBeFalse();
        result.Message.ShouldContain("uprawnień zapisu");
    }

    [Fact]
    public async Task Missing_base_branch_is_reported()
    {
        var gh = CreateGh(command => command.Contains("/branches/")
            ? new CommandResult(1, "", "gh: Branch not found (HTTP 404)")
            : new CommandResult(0, """{"archived":false,"permissions":{"push":true}}""", ""));

        var result = await gh.PreflightAsync(Repo, CancellationToken.None);

        result.Ok.ShouldBeFalse();
        result.Message.ShouldContain("main");
    }

    [Fact]
    public async Task Preflight_uses_only_api_reads()
    {
        var commands = new List<string>();
        var gh = CreateGh(command =>
        {
            commands.Add(command);
            return new CommandResult(0, """{"archived":false,"permissions":{"push":true}}""", "");
        });

        var result = await gh.PreflightAsync(Repo, CancellationToken.None);

        result.Ok.ShouldBeTrue(result.Message);
        commands.ShouldAllBe(p => p.StartsWith("api repos/contoso/contoso-sklep") && !p.Contains("-X") && !p.Contains("--method") && !p.Contains("-f "));
    }

    [Fact]
    public void Checks_in_progress_are_not_completed_and_red_check_fails_result()
    {
        GitHubCli.EvaluateChecks("""{"check_runs":[{"name":"test","status":"in_progress","conclusion":null}]}""")
            .ShouldBe(new StatusChecks(false, false, "0 z 1 zielone, 1 w toku"));

        var red = GitHubCli.EvaluateChecks("""{"check_runs":[{"name":"a","status":"completed","conclusion":"success"},{"name":"test (catalog)","status":"completed","conclusion":"failure"}]}""");
        red.Completed.ShouldBeTrue();
        red.Ok.ShouldBeFalse();
        red.Description.ShouldContain("test (catalog): failure");

        GitHubCli.EvaluateChecks("""{"check_runs":[{"name":"a","status":"completed","conclusion":"success"}]}""").Ok.ShouldBeTrue();
        GitHubCli.EvaluateChecks("""{"check_runs":[]}""").Completed.ShouldBeFalse();
    }

    [Fact]
    public async Task Agent_pull_request_is_searched_by_creation_time_and_copilot_branch()
    {
        var since = DateTimeOffset.Parse("2025-01-02T10:00:00Z");
        var gh = CreateGh(_ => new CommandResult(0, """
            [
              {"html_url":"https://github.com/contoso/contoso-sklep/pull/9","created_at":"2025-01-02T11:00:00Z","head":{"ref":"feature/reczny"}},
              {"html_url":"https://github.com/contoso/contoso-sklep/pull/8","created_at":"2025-01-02T10:30:00Z","head":{"ref":"copilot/naglowki"}},
              {"html_url":"https://github.com/contoso/contoso-sklep/pull/3","created_at":"2025-01-01T10:30:00Z","head":{"ref":"copilot/stary"}}
            ]
            """, ""));

        (await gh.FindPrAsync(Repo, since, [], CancellationToken.None)).ShouldBe("https://github.com/contoso/contoso-sklep/pull/8");
    }

    private const string TwoAgentPrs = """
        [
          {"html_url":"https://github.com/contoso/contoso-sklep/pull/8","created_at":"2025-01-02T10:30:00Z","head":{"ref":"copilot/a"}},
          {"html_url":"https://github.com/contoso/contoso-sklep/pull/9","created_at":"2025-01-02T10:31:00Z","head":{"ref":"copilot/b"}}
        ]
        """;

    [Fact]
    public async Task When_several_agent_pull_requests_match_we_do_not_guess_which_belongs_to_worker()
    {
        var gh = CreateGh(_ => new CommandResult(0, TwoAgentPrs, ""));

        (await gh.FindPrAsync(Repo, DateTimeOffset.Parse("2025-01-02T10:00:00Z"), [], CancellationToken.None)).ShouldBeNull();
    }

    [Fact]
    public async Task Pull_requests_assigned_to_other_workers_are_skipped_in_search()
    {
        var gh = CreateGh(_ => new CommandResult(0, TwoAgentPrs, ""));

        var result = await gh.FindPrAsync(Repo, DateTimeOffset.Parse("2025-01-02T10:00:00Z"),
            ["https://github.com/contoso/contoso-sklep/pull/8"], CancellationToken.None);

        result.ShouldBe("https://github.com/contoso/contoso-sklep/pull/9");
    }

    [Fact]
    public async Task Transient_checks_read_error_does_not_end_gate_but_permanent_does()
    {
        var transient = await CreateGh(_ => new CommandResult(1, "", "gh: Bad Gateway (HTTP 502)"))
            .StatusChecksAsync(Repo, "https://github.com/contoso/contoso-sklep/pull/42", CancellationToken.None);
        var permanent = await CreateGh(_ => new CommandResult(1, "", "gh: Not Found (HTTP 404)"))
            .StatusChecksAsync(Repo, "https://github.com/contoso/contoso-sklep/pull/42", CancellationToken.None);

        transient.Unavailable.ShouldBeTrue();
        transient.Completed.ShouldBeFalse();
        permanent.Unavailable.ShouldBeFalse();
        permanent.Completed.ShouldBeTrue();
        permanent.Ok.ShouldBeFalse();
    }

    [Fact]
    public async Task Diff_retries_read_on_transient_error()
    {
        var calls = 0;
        var gh = new GitHubCli((_, _) => Task.FromResult(++calls < 3 ? new CommandResult(1, "", "gh: Bad Gateway (HTTP 502)") : new CommandResult(0, "diff --git a/x b/x", "")),
            retryDelay: TimeSpan.Zero);

        var diff = await gh.DiffAsync(Repo, "https://github.com/contoso/contoso-sklep/pull/42", CancellationToken.None);

        diff.ShouldBe("diff --git a/x b/x");
        calls.ShouldBe(3);
    }

    [Fact]
    public async Task Diff_reports_GitHub_read_error_after_retries_and_permanent_error_immediately()
    {
        var transientCalls = 0;
        var gh = new GitHubCli((_, _) => { transientCalls++; return Task.FromResult(new CommandResult(1, "", "gh: Bad Gateway (HTTP 502)")); },
            retryDelay: TimeSpan.Zero);
        await Should.ThrowAsync<GitHubReadException>(() => gh.DiffAsync(Repo, "https://github.com/contoso/contoso-sklep/pull/42", CancellationToken.None));
        transientCalls.ShouldBe(3);

        var permanentCalls = 0;
        var gh404 = new GitHubCli((_, _) => { permanentCalls++; return Task.FromResult(new CommandResult(1, "", "gh: Not Found (HTTP 404)")); },
            retryDelay: TimeSpan.Zero);
        var error = await Should.ThrowAsync<InvalidOperationException>(() => gh404.DiffAsync(Repo, "https://github.com/contoso/contoso-sklep/pull/42", CancellationToken.None));
        error.ShouldNotBeOfType<GitHubReadException>();
        permanentCalls.ShouldBe(1);
    }

    [Fact]
    public async Task Timeout_with_pr_number_containing_404_stays_transient_error()
    {
        var limit = new CommandResult(124, "", "przekroczono limit 60 s: gh api repos/contoso/contoso-sklep/pulls/404/files");
        var url = "https://github.com/contoso/contoso-sklep/pull/404";

        var checks = await CreateGh(_ => limit).StatusChecksAsync(Repo, url, CancellationToken.None);
        var gh = new GitHubCli((_, _) => Task.FromResult(limit), retryDelay: TimeSpan.Zero);

        checks.Unavailable.ShouldBeTrue();
        await Should.ThrowAsync<GitHubReadException>(() => gh.FilesAsync(Repo, url, CancellationToken.None));
    }

    [Fact]
    public async Task Pr_search_retries_transient_error_and_reports_read_error_after_retries()
    {
        var calls = 0;
        var gh = new GitHubCli((_, _) => Task.FromResult(++calls < 3 ? new CommandResult(1, "", "gh: Bad Gateway (HTTP 502)") : new CommandResult(0, TwoAgentPrs, "")),
            retryDelay: TimeSpan.Zero);
        (await gh.FindPrAsync(Repo, DateTimeOffset.Parse("2025-01-02T10:00:00Z"), ["https://github.com/contoso/contoso-sklep/pull/8"], CancellationToken.None))
            .ShouldBe("https://github.com/contoso/contoso-sklep/pull/9");
        calls.ShouldBe(3);

        var always = new GitHubCli((_, _) => Task.FromResult(new CommandResult(1, "", "gh: Bad Gateway (HTTP 502)")), retryDelay: TimeSpan.Zero);
        await Should.ThrowAsync<GitHubReadException>(() => always.FindPrAsync(Repo, DateTimeOffset.UnixEpoch, [], CancellationToken.None));
    }

    [Fact]
    public async Task Pull_request_file_list_includes_previous_names_and_all_pages()
    {
        var commands = new List<string>();
        var gh = CreateGh(command =>
        {
            commands.Add(command);
            return new CommandResult(0, "services/catalog/a.cs\nservices/cart/stary.cs\n\nservices/catalog/b.cs\n", "");
        });

        var files = await gh.FilesAsync(Repo, "https://github.com/contoso/contoso-sklep/pull/42", CancellationToken.None);

        files.ShouldBe(["services/catalog/a.cs", "services/cart/stary.cs", "services/catalog/b.cs"]);
        commands.Single().ShouldContain("pulls/42/files");
        commands.Single().ShouldContain("--paginate");
        commands.Single().ShouldContain("previous_filename");
    }

    [Theory]
    [InlineData("https://github.com/contoso/contoso-sklep/pull/42", "42")]
    [InlineData("https://github.com/contoso/contoso-sklep/pull/42/", "42")]
    public void Pull_request_number_is_extracted_from_url(string url, string number) => GitHubCli.PrNumber(url).ShouldBe(number);

    [Fact]
    public void Session_start_is_recognized_by_producer()
    {
        var evt = new SessionStartEvent
        {
            Data = new SessionStartData
            {
                CopilotVersion = "1.0.123",
                Producer = "copilot-agent",
                SessionId = "s-1",
                StartTime = DateTimeOffset.UtcNow,
                Version = 1,
            },
        };

        SdkCloudSession.IsStartFromProducer(evt, "copilot-agent").ShouldBeTrue();
        SdkCloudSession.IsStartFromProducer(evt, "copilot-cli").ShouldBeFalse();
    }
}
