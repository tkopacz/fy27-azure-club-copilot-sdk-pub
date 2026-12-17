using AzureClub.P4.Factory;

namespace AzureClub.P4.Factory.Tests;

public sealed class CloudBackendTests
{
    private static readonly CloudRepository Repo = new("contoso", "contoso-sklep", "main");

    private static Worker NewWorker() => new("ab12", "catalog", "dodaj nagłówki", "chmura");

    private static CloudBackend NewBackend(FakeCloudSession session, FakeGitHub github, FakeCloudSessionFactory? factory = null,
        Func<Worker, string, Task<GateResult>>? reviewer = null) =>
        new(factory ?? new FakeCloudSessionFactory(session), github, Repo,
            reviewer ?? ((_, _) => Task.FromResult(new GateResult(true, "werdykt: ok"))),
            new CloudOptions { StartTimeout = TimeSpan.FromSeconds(1), PollInterval = TimeSpan.FromMilliseconds(5), ChecksTimeout = TimeSpan.FromMilliseconds(100) });

    [Theory]
    [InlineData("contoso/contoso-sklep", "contoso", "contoso-sklep")]
    [InlineData("  contoso/contoso-sklep  ", "contoso", "contoso-sklep")]
    public void Repository_parses_owner_and_name(string input, string owner, string name)
    {
        var repo = CloudRepository.Parse(input, "main");

        repo.Owner.ShouldBe(owner);
        repo.Name.ShouldBe(name);
        repo.FullName.ShouldBe($"{owner}/{name}");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("tylko-nazwa")]
    [InlineData("a/b/c")]
    [InlineData("/nazwa")]
    public void Invalid_repository_gives_readable_error(string? input)
    {
        var error = Should.Throw<FormatException>(() => CloudRepository.Parse(input, "main"));

        error.Message.ShouldContain("--repo wlasciciel/nazwa");
    }

    [Fact]
    public async Task Missing_repository_or_permissions_ends_with_readable_error_before_session_creation()
    {
        var github = new FakeGitHub { Preflight = new PreflightResult(false, "repozytorium contoso/contoso-sklep nie istnieje albo konto nie ma do niego dostępu (404)") };
        var factory = new FakeCloudSessionFactory(new FakeCloudSession());
        var backend = NewBackend(factory.Session, github, factory);

        var error = await Should.ThrowAsync<InvalidOperationException>(() => backend.RunAsync(NewWorker(), CancellationToken.None));

        error.Message.ShouldContain("nie istnieje albo konto nie ma do niego dostępu");
        factory.Created.ShouldBe(0, "bez preflightu nie wolno tworzyć sesji chmurowej (to uruchamia zdalnego agenta)");
    }

    [Fact]
    public async Task Sdk_refusal_on_session_creation_has_requirement_hints()
    {
        var factory = new FakeCloudSessionFactory(new FakeCloudSession()) { Error = new InvalidOperationException("cloud sessions are not enabled for this organization") };
        var backend = NewBackend(factory.Session, new FakeGitHub(), factory);

        var error = await Should.ThrowAsync<InvalidOperationException>(() => backend.RunAsync(NewWorker(), CancellationToken.None));

        error.Message.ShouldContain("cloud sessions are not enabled");
        error.Message.ShouldContain("cloud agent");
    }

    [Fact]
    public async Task Cloud_worker_waits_for_copilot_agent_start_and_records_link_and_pull_request()
    {
        var session = new FakeCloudSession { Id = "sesja-123", Respond = "Gotowe: https://github.com/contoso/contoso-sklep/pull/42 — opis zmian i testów." };
        var worker = NewWorker();
        var backend = NewBackend(session, new FakeGitHub());

        await backend.RunAsync(worker, CancellationToken.None);

        session.ExpectedProducer.ShouldBe("copilot-agent");
        session.Order.ShouldBe(["start", "wyslij"], "zadanie wolno wysłać dopiero po session.start od copilot-agent");
        worker.LinkMissionControl.ShouldBe("https://github.com/copilot/tasks/sesja-123");
        worker.PrUrl.ShouldBe("https://github.com/contoso/contoso-sklep/pull/42");
        session.SentPrompts.Single().ShouldContain("pull request");
        session.SentPrompts.Single().ShouldContain("dodaj nagłówki");
    }

    [Fact]
    public async Task Pull_request_is_searched_in_api_when_agent_gave_no_link()
    {
        var session = new FakeCloudSession { Respond = "Zrobione." };
        var github = new FakeGitHub { Pr = "https://github.com/contoso/contoso-sklep/pull/7" };
        var worker = NewWorker();

        await NewBackend(session, github).RunAsync(worker, CancellationToken.None);

        worker.PrUrl.ShouldBe("https://github.com/contoso/contoso-sklep/pull/7");
    }

    [Fact]
    public async Task Missing_pull_request_after_agent_work_is_an_error_not_success()
    {
        var session = new FakeCloudSession { Respond = "Zrobione." };

        var error = await Should.ThrowAsync<InvalidOperationException>(
            () => NewBackend(session, new FakeGitHub()).RunAsync(NewWorker(), CancellationToken.None));

        error.Message.ShouldContain("pull request");
    }

    [Fact]
    public async Task Pull_request_link_from_another_repository_is_ignored()
    {
        var session = new FakeCloudSession { Respond = "Zob. https://github.com/inny/repo/pull/1" };

        var error = await Should.ThrowAsync<InvalidOperationException>(
            () => NewBackend(session, new FakeGitHub()).RunAsync(NewWorker(), CancellationToken.None));

        error.Message.ShouldContain("pull request");
    }

    [Fact]
    public async Task Remote_worker_that_fails_to_connect_gives_readable_error_and_gets_no_task()
    {
        var session = new FakeCloudSession { StartError = new TimeoutException("nie doczekano session.start") };

        var error = await Should.ThrowAsync<InvalidOperationException>(
            () => NewBackend(session, new FakeGitHub()).RunAsync(NewWorker(), CancellationToken.None));

        error.Message.ShouldContain("copilot-agent");
        session.SentPrompts.ShouldBeEmpty();
    }

    [Fact]
    public async Task Tests_gate_waits_for_pull_request_checks_to_complete()
    {
        var github = new FakeGitHub();
        github.Checks.Enqueue(new StatusChecks(false, false, "w toku"));
        github.Checks.Enqueue(new StatusChecks(true, true, "2 z 2 zielone"));
        var worker = NewWorker();
        worker.PrUrl = "https://github.com/contoso/contoso-sklep/pull/42";

        var result = await NewBackend(new FakeCloudSession(), github).RunTestsAsync(worker, CancellationToken.None);

        result.Ok.ShouldBeTrue(result.Summary);
        result.Summary.ShouldContain("2 z 2 zielone");
    }

    [Fact]
    public async Task Red_checks_fail_tests_gate()
    {
        var github = new FakeGitHub();
        github.Checks.Enqueue(new StatusChecks(true, false, "test (catalog): failure"));
        var worker = NewWorker();
        worker.PrUrl = "https://github.com/contoso/contoso-sklep/pull/42";

        var result = await NewBackend(new FakeCloudSession(), github).RunTestsAsync(worker, CancellationToken.None);

        result.Ok.ShouldBeFalse();
        result.Summary.ShouldContain("failure");
    }

    [Fact]
    public async Task Checks_not_finishing_within_limit_fail_the_gate()
    {
        var github = new FakeGitHub { DefaultChecks = new StatusChecks(false, false, "w toku") };
        var worker = NewWorker();
        worker.PrUrl = "https://github.com/contoso/contoso-sklep/pull/42";

        var result = await NewBackend(new FakeCloudSession(), github).RunTestsAsync(worker, CancellationToken.None);

        result.Ok.ShouldBeFalse();
        result.Summary.ShouldContain("nie zakończyły się");
    }

    [Fact]
    public async Task Tests_gate_without_pull_request_fails()
    {
        var result = await NewBackend(new FakeCloudSession(), new FakeGitHub()).RunTestsAsync(NewWorker(), CancellationToken.None);

        result.Ok.ShouldBeFalse();
    }

    [Fact]
    public async Task Review_gets_diff_fetched_by_host()
    {
        var github = new FakeGitHub { Diff = "diff --git a/services/catalog/src/Program.cs b/services/catalog/src/Program.cs" };
        string? receivedDiff = null;
        var backend = NewBackend(new FakeCloudSession(), github, reviewer: (_, diff) =>
        {
            receivedDiff = diff;
            return Task.FromResult(new GateResult(true, "werdykt: ok"));
        });
        var worker = NewWorker();
        worker.PrUrl = "https://github.com/contoso/contoso-sklep/pull/42";

        var result = await backend.ReviewAsync(worker, CancellationToken.None);

        result.Ok.ShouldBeTrue();
        receivedDiff.ShouldBe("diff --git a/services/catalog/src/Program.cs b/services/catalog/src/Program.cs");
    }

    [Fact]
    public async Task Pull_request_with_changes_outside_service_directory_fails_review()
    {
        var github = new FakeGitHub
        {
            Files = ["services/catalog/src/Program.cs", ".github/workflows/deploy.yml", "services/catalog/../cart/Program.cs", "docs/services/catalog/x.md"],
        };
        var reviewerCalled = false;
        var backend = NewBackend(new FakeCloudSession(), github, reviewer: (_, _) =>
        {
            reviewerCalled = true;
            return Task.FromResult(new GateResult(true, "werdykt: ok"));
        });
        var worker = NewWorker();
        worker.PrUrl = "https://github.com/contoso/contoso-sklep/pull/42";

        var result = await backend.ReviewAsync(worker, CancellationToken.None);

        result.Ok.ShouldBeFalse();
        result.Unavailable.ShouldBeFalse();
        result.Summary.ShouldContain(".github/workflows/deploy.yml");
        result.Summary.ShouldContain("services/catalog/../cart/Program.cs");
        result.Summary.ShouldContain("docs/services/catalog/x.md");
        result.Summary.ShouldNotContain("services/catalog/src/Program.cs");
        reviewerCalled.ShouldBeFalse("recenzent nie powinien oceniać zmian, których worker nie miał prawa wprowadzić");
    }

    [Fact]
    public async Task Transient_GitHub_outage_during_review_is_inconclusive_not_worker_failure()
    {
        var github = new FakeGitHub { ReadError = new GitHubReadException("gh: Bad Gateway (HTTP 502)") };
        var reviewerCalled = false;
        var backend = NewBackend(new FakeCloudSession(), github, reviewer: (_, _) =>
        {
            reviewerCalled = true;
            return Task.FromResult(new GateResult(true, "werdykt: ok"));
        });
        var worker = NewWorker();
        worker.PrUrl = "https://github.com/contoso/contoso-sklep/pull/42";

        var result = await backend.ReviewAsync(worker, CancellationToken.None);

        result.Ok.ShouldBeFalse();
        result.Unavailable.ShouldBeTrue();
        result.Summary.ShouldContain("502");
        reviewerCalled.ShouldBeFalse();
    }

    [Fact]
    public async Task Transient_checks_read_error_keeps_polling_instead_of_failing_gate()
    {
        var github = new FakeGitHub();
        github.Checks.Enqueue(new StatusChecks(false, false, "chwilowy błąd GitHub", Unavailable: true));
        github.Checks.Enqueue(new StatusChecks(true, true, "2 z 2 zielone"));
        var worker = NewWorker();
        worker.PrUrl = "https://github.com/contoso/contoso-sklep/pull/42";

        var result = await NewBackend(new FakeCloudSession(), github).RunTestsAsync(worker, CancellationToken.None);

        result.Ok.ShouldBeTrue(result.Summary);
        result.Unavailable.ShouldBeFalse();
    }

    [Fact]
    public async Task Checks_unresolved_within_limit_are_inconclusive_because_worker_fix_changes_nothing()
    {
        var github = new FakeGitHub { DefaultChecks = new StatusChecks(false, false, "chwilowy błąd GitHub", Unavailable: true) };
        var worker = NewWorker();
        worker.PrUrl = "https://github.com/contoso/contoso-sklep/pull/42";

        var result = await NewBackend(new FakeCloudSession(), github).RunTestsAsync(worker, CancellationToken.None);

        result.Ok.ShouldBeFalse();
        result.Unavailable.ShouldBeTrue();
    }

    [Fact]
    public async Task Revision_keeps_pull_request_when_agent_does_not_repeat_link()
    {
        var session = new FakeCloudSession { Respond = "PR: https://github.com/contoso/contoso-sklep/pull/42" };
        var github = new FakeGitHub();
        var backend = NewBackend(session, github);
        var worker = NewWorker();
        await backend.RunAsync(worker, CancellationToken.None);
        session.Respond = "Zaktualizowano gałąź pull requesta.";

        await backend.ReviseAsync(worker, "Uwaga recenzenta: dodaj HSTS", CancellationToken.None);

        worker.PrUrl.ShouldBe("https://github.com/contoso/contoso-sklep/pull/42");
        github.FindPrCalls.ShouldBe(0, "istniejący pull request workera nie jest wyszukiwany od nowa");
    }

    [Fact]
    public async Task Pull_request_of_another_worker_is_not_assigned_twice()
    {
        var session = new FakeCloudSession { Respond = "PR: https://github.com/contoso/contoso-sklep/pull/42" };
        var backend = NewBackend(session, new FakeGitHub());
        await backend.RunAsync(NewWorker(), CancellationToken.None);

        var error = await Should.ThrowAsync<InvalidOperationException>(
            () => backend.RunAsync(new Worker("cd34", "cart", "zadanie", "chmura"), CancellationToken.None));

        error.Message.ShouldContain("ab12");
        error.Message.ShouldContain("pull/42");
    }

    [Fact]
    public async Task Pull_request_search_skips_those_assigned_to_other_workers()
    {
        var session = new FakeCloudSession { Respond = "PR: https://github.com/contoso/contoso-sklep/pull/42" };
        var github = new FakeGitHub();
        var backend = NewBackend(session, github);
        await backend.RunAsync(NewWorker(), CancellationToken.None);
        session.Respond = "Zrobione.";
        github.Pr = "https://github.com/contoso/contoso-sklep/pull/42";

        var error = await Should.ThrowAsync<InvalidOperationException>(
            () => backend.RunAsync(new Worker("cd34", "cart", "zadanie", "chmura"), CancellationToken.None));

        error.Message.ShouldContain("pull request");
    }

    [Fact]
    public async Task Revision_goes_to_same_cloud_session_and_closing_creates_no_patch_or_push()
    {
        var session = new FakeCloudSession { Respond = "PR: https://github.com/contoso/contoso-sklep/pull/42" };
        var backend = NewBackend(session, new FakeGitHub());
        var worker = NewWorker();
        await backend.RunAsync(worker, CancellationToken.None);

        await backend.ReviseAsync(worker, "Uwaga recenzenta: dodaj HSTS", CancellationToken.None);
        var patch = await backend.CreatePatchAsync(worker, CancellationToken.None);
        await backend.StopAsync(worker);

        session.SentPrompts.Count.ShouldBe(2);
        session.SentPrompts[1].ShouldContain("dodaj HSTS");
        patch.ShouldBeNull("w chmurze artefaktem jest pull request do akceptacji człowieka");
        session.Disposed.ShouldBeTrue();
    }

    [Fact]
    public void Pull_request_link_is_extracted_only_for_correct_repository()
    {
        CloudBackend.FindPr("Zobacz https://github.com/contoso/contoso-sklep/pull/42/files oraz https://github.com/x/y/pull/1", Repo)
            .ShouldBe("https://github.com/contoso/contoso-sklep/pull/42");
        CloudBackend.FindPr("brak linku", Repo).ShouldBeNull();
    }

    [Fact]
    public void Cloud_policy_allows_writes_only_in_service_directory_regardless_of_remote_repo_root()
    {
        CloudPolicy.Evaluate(PermissionRequests.Write("/home/runner/work/contoso-sklep/contoso-sklep/services/catalog/src/Catalog.Api/Program.cs"), "catalog")
            .Allowed.ShouldBeTrue();
        CloudPolicy.Evaluate(PermissionRequests.Write("services/catalog/tests/NaglowkiTests.cs"), "catalog")
            .Allowed.ShouldBeTrue();
        CloudPolicy.Evaluate(PermissionRequests.Write("/home/runner/work/contoso-sklep/contoso-sklep/services/cart/src/Program.cs"), "catalog")
            .Allowed.ShouldBeFalse();
        CloudPolicy.Evaluate(PermissionRequests.Write("/home/runner/work/contoso-sklep/contoso-sklep/.github/workflows/x.yml"), "catalog")
            .Allowed.ShouldBeFalse();
        CloudPolicy.Evaluate(PermissionRequests.Write("services/catalog/../cart/Program.cs"), "catalog")
            .Allowed.ShouldBeFalse();
    }

    [Fact]
    public void Cloud_policy_requires_service_directory_as_first_services_not_nested()
    {
        CloudPolicy.Evaluate(PermissionRequests.Write("services/payments/services/catalog/x.cs"), "catalog").Allowed.ShouldBeFalse();
        CloudPolicy.Evaluate(PermissionRequests.Write("/home/runner/work/r/r/services/payments/services/catalog/x.cs"), "catalog").Allowed.ShouldBeFalse();
        CloudPolicy.Evaluate(PermissionRequests.Write("/home/runner/work/r/r/services/payments/services/catalog/x.cs"), "payments").Allowed.ShouldBeTrue();
    }

    [Theory]
    [InlineData("services/catalog/src/Program.cs", true)]
    [InlineData("services/catalog/tests/NaglowkiTests.cs", true)]
    [InlineData("services/catalog/plik z \\ ukosnikiem.cs", true)]
    [InlineData("services/cart/src/Program.cs", false)]
    [InlineData(".github/workflows/catalog.yml", false)]
    [InlineData("docs/services/catalog/x.md", false)]
    [InlineData("services/catalog", false)]
    [InlineData("services/catalog/../cart/x.cs", false)]
    [InlineData("services/cart/..\\catalog/f.cs", false)]
    [InlineData(".github/workflows/..\\..\\services\\catalog\\x.yml", false)]
    [InlineData("services//catalog/x.cs", false)]
    public void Pull_request_file_is_in_service_directory_only_when_posix_path_confirms_it(string file, bool expected) =>
        CloudPolicy.IsFileInServiceDirectory(file, "catalog").ShouldBe(expected);

    [Fact]
    public void Cloud_policy_does_not_treat_backslash_as_separator()
    {
        CloudPolicy.Evaluate(PermissionRequests.Write("services/cart/..\\catalog/f.cs"), "catalog").Allowed.ShouldBeFalse();
        CloudPolicy.Evaluate(PermissionRequests.Write("services\\catalog\\x.cs"), "catalog").Allowed.ShouldBeFalse();
    }

    [Fact]
    public async Task GitHub_read_failure_during_pr_search_is_not_reported_as_missing_pull_request()
    {
        var session = new FakeCloudSession { Respond = "Zrobione." };
        var github = new FakeGitHub { SearchError = new GitHubReadException("gh: Bad Gateway (HTTP 502) (po 3 próbach)") };

        var error = await Should.ThrowAsync<InvalidOperationException>(
            () => NewBackend(session, github).RunAsync(NewWorker(), CancellationToken.None));

        error.Message.ShouldContain("niedostępny");
        error.Message.ShouldContain("Bad Gateway");
        error.Message.ShouldNotContain("jednoznacznie");
    }

    [Theory]
    [InlineData("/tmp/../etc/cron.d/x", false)]
    [InlineData("/tmp/./../root/.bashrc", false)]
    [InlineData("\\tmp\\..\\etc\\x", false)]
    [InlineData("/tmp/wynik.txt", true)]
    [InlineData("/tmp/podkatalog/../wynik.txt", true)]
    public void Cloud_policy_normalizes_redirect_paths_to_tmp(string path, bool allowed) =>
        CloudPolicy.Evaluate(PermissionRequests.Shell("echo x > " + path, redirect: true, paths: [path]), "catalog").Allowed.ShouldBe(allowed);
}

internal sealed class FakeCloudSession : ICloudSession
{
    public string Id { get; set; } = "sesja-1";

    public string Respond { get; set; } = "";

    public Exception? StartError { get; set; }

    public string? ExpectedProducer { get; private set; }

    public List<string> Order { get; } = [];

    public List<string> SentPrompts { get; } = [];

    public bool Disposed { get; private set; }

    public Task WaitForStartAsync(string producer, TimeSpan limit, CancellationToken ct)
    {
        ExpectedProducer = producer;
        Order.Add("start");
        return StartError is null ? Task.CompletedTask : Task.FromException(StartError);
    }

    public Task<string?> SendAsync(string prompt, CancellationToken ct)
    {
        Order.Add("wyslij");
        SentPrompts.Add(prompt);
        return Task.FromResult<string?>(Respond);
    }

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return ValueTask.CompletedTask;
    }
}

internal sealed class FakeCloudSessionFactory(FakeCloudSession session) : ICloudSessionFactory
{
    public FakeCloudSession Session { get; } = session;

    public Exception? Error { get; set; }

    public int Created { get; private set; }

    public Task<ICloudSession> CreateAsync(CloudRepository repo, Worker worker, CancellationToken ct)
    {
        if (Error is not null)
            throw Error;
        Created++;
        return Task.FromResult<ICloudSession>(Session);
    }
}

internal sealed class FakeGitHub : IGitHubReader
{
    public PreflightResult Preflight { get; set; } = new(true, "ok");

    public string? Pr { get; set; }

    public string Diff { get; set; } = "";

    public List<string> Files { get; set; } = ["services/catalog/src/Program.cs", "services/catalog/tests/NaglowkiTests.cs"];

    public Exception? ReadError { get; set; }

    public Exception? SearchError { get; set; }

    public int FindPrCalls { get; private set; }

    public Queue<StatusChecks> Checks { get; } = new();

    public StatusChecks DefaultChecks { get; set; } = new(true, true, "zielone");

    public Task<PreflightResult> PreflightAsync(CloudRepository repo, CancellationToken ct) => Task.FromResult(Preflight);

    public Task<string?> FindPrAsync(CloudRepository repo, DateTimeOffset since, IReadOnlyCollection<string> skip, CancellationToken ct)
    {
        FindPrCalls++;
        if (SearchError is not null)
            return Task.FromException<string?>(SearchError);
        return Task.FromResult(Pr is not null && skip.Contains(Pr) ? null : Pr);
    }

    public Task<StatusChecks> StatusChecksAsync(CloudRepository repo, string prUrl, CancellationToken ct) =>
        Task.FromResult(Checks.Count > 0 ? Checks.Dequeue() : DefaultChecks);

    public Task<string> DiffAsync(CloudRepository repo, string prUrl, CancellationToken ct) =>
        ReadError is null ? Task.FromResult(Diff) : Task.FromException<string>(ReadError);

    public Task<IReadOnlyList<string>> FilesAsync(CloudRepository repo, string prUrl, CancellationToken ct) =>
        ReadError is null ? Task.FromResult<IReadOnlyList<string>>(Files) : Task.FromException<IReadOnlyList<string>>(ReadError);
}
