using AzureClub.P4.Factory;
using Microsoft.Copilot;

namespace AzureClub.P4.Factory.Tests;

public sealed class PermissionPolicyTests
{
    private static readonly WorkerPolicy Policy = new("catalog");

    private static PermissionRequestWrite Write(string file) => PermissionRequests.Write(file);

    [Theory]
    [InlineData("/work/repo/services/catalog/src/Catalog.Api/Program.cs")]
    [InlineData("/work/repo/services/catalog/tests/Catalog.Api.Tests/NaglowkiTests.cs")]
    [InlineData("services/catalog/src/Catalog.Api/Program.cs")]
    [InlineData("/work/repo/services/catalog/src/../tests/X.cs")]
    public void Write_in_service_directory_is_allowed(string file) =>
        Policy.Evaluate(Write(file)).Allowed.ShouldBeTrue();

    [Fact]
    public async Task Forced_write_request_outside_service_is_denied_and_logged_to_worker()
    {
        var log = new List<string>();
        var policy = new WorkerPolicy("catalog", log.Add);

        var refusal = await policy.OnRequest(Write("/work/repo/services/cart/poza.txt"), new PermissionInvocation());
        var approval = await policy.OnRequest(Write("/work/repo/services/catalog/ok.txt"), new PermissionInvocation());

        refusal.Kind.ShouldBe("reject");
        approval.Kind.ShouldBe("approve-once");
        log.Count.ShouldBe(1);
        log[0].ShouldContain("polityka zgód: odmowa");
        log[0].ShouldContain("services/cart/poza.txt");
    }

    [Theory]
    [InlineData("/work/repo/services/cart/src/Cart.Api/Program.cs")]
    [InlineData("/work/repo/README.md")]
    [InlineData("/work/repo/.github/workflows/catalog.yml")]
    [InlineData("/work/repo/services/catalog/../cart/x.cs")]
    [InlineData("/work/repo/services/catalog")]
    [InlineData("/work/repo/services/catalog2/x.cs")]
    [InlineData("/etc/passwd")]
    [InlineData("/home/worker/.bashrc")]
    [InlineData("README.md")]
    [InlineData("../../../etc/passwd")]
    public void Write_outside_service_directory_is_rejected(string file)
    {
        var verdict = Policy.Evaluate(Write(file));

        verdict.Allowed.ShouldBeFalse();
        verdict.Reason.ShouldContain("services/catalog");
    }

    [Fact]
    public void Multi_file_write_requires_allowed_path_for_each()
    {
        var request = PermissionRequests.Write("/work/repo/services/catalog/a.cs",
            PermissionRequests.Edit("/work/repo/services/catalog/b.cs"),
            PermissionRequests.Edit("/work/repo/services/cart/c.cs"));

        Policy.Evaluate(request).Allowed.ShouldBeFalse();
    }

    [Theory]
    [InlineData("/proc/1/environ")]
    [InlineData("/run/secrets/token")]
    [InlineData("/home/worker/.copilot/config.json")]
    [InlineData("/")]
    [InlineData("/proc")]
    [InlineData("/run")]
    [InlineData("/home/worker")]
    [InlineData("/work/repo/../../proc/1/environ")]
    public void Reading_sensitive_paths_and_their_ancestors_is_rejected(string file) =>
        Policy.Evaluate(PermissionRequests.Read(file)).Allowed.ShouldBeFalse();

    [Theory]
    [InlineData("/work/repo/services/cart/src/Program.cs")]
    [InlineData("/usr/share/dotnet/dotnet")]
    [InlineData("/home/worker/.nuget/packages")]
    [InlineData("/work/repo")]
    public void Reading_code_and_tools_is_allowed(string file) =>
        Policy.Evaluate(PermissionRequests.Read(file)).Allowed.ShouldBeTrue();

    [Fact]
    public void Shell_with_write_redirect_outside_service_directory_is_rejected()
    {
        var request = PermissionRequests.Shell("echo x > /work/repo/poza.txt", redirect: true, paths: ["/work/repo/poza.txt"]);

        Policy.Evaluate(request).Allowed.ShouldBeFalse();
    }

    [Fact]
    public void Shell_with_redirect_to_service_directory_and_dotnet_test_are_allowed()
    {
        var redirect = PermissionRequests.Shell("echo ok > /work/repo/services/catalog/ok.txt", redirect: true,
            paths: ["/work/repo/services/catalog/ok.txt"]);
        var test = PermissionRequests.Shell("dotnet test");

        Policy.Evaluate(redirect).Allowed.ShouldBeTrue();
        Policy.Evaluate(test).Allowed.ShouldBeTrue();
    }

    [Fact]
    public void Shell_requesting_sandbox_bypass_is_rejected()
    {
        var request = PermissionRequests.Shell("dotnet test", bypass: true);

        Policy.Evaluate(request).Allowed.ShouldBeFalse();
    }

    [Theory]
    [InlineData("https://packagefeedproxy.microsoft.io/nuget/v3/index.json", true)]
    [InlineData("https://ms-feed-25.pkgs.visualstudio.com/x/_packaging/y/nuget/v3/flat2/", true)]
    [InlineData("https://bbtvsblobprodcus481.vsblob.vsassets.io/b-1/a.blob", true)]
    [InlineData("https://api.nuget.org/v3/index.json", false)]
    [InlineData("https://globalcdn.nuget.org/packages/a.nupkg", false)]
    [InlineData("https://pkgs.visualstudio.com/", false)]
    [InlineData("https://evilpkgs.visualstudio.com/", false)]
    [InlineData("https://example.com/", false)]
    [InlineData("https://packagefeedproxy.microsoft.io.evil.example/", false)]
    public void Url_only_from_allowed_hosts_list(string url, bool allowed) =>
        Policy.Evaluate(PermissionRequests.Url(url)).Allowed.ShouldBe(allowed);

    [Fact]
    public void Mcp_and_custom_tools_are_rejected()
    {
        Policy.Evaluate(PermissionRequests.Mcp()).Allowed.ShouldBeFalse();
        Policy.Evaluate(PermissionRequests.CustomTool("x")).Allowed.ShouldBeFalse();
    }

    [Fact]
    public void Reviewer_is_read_only_and_does_not_read_secrets()
    {
        WorkerPolicy.EvaluateReviewer(PermissionRequests.Read("/work/repo/services/catalog/src/Catalog.Api/Program.cs")).Allowed.ShouldBeTrue();
        WorkerPolicy.EvaluateReviewer(PermissionRequests.Read("/proc/1/environ")).Allowed.ShouldBeFalse();
        WorkerPolicy.EvaluateReviewer(PermissionRequests.Write("/work/repo/services/catalog/a.cs")).Allowed.ShouldBeFalse();
        WorkerPolicy.EvaluateReviewer(PermissionRequests.Shell("cat /etc/passwd")).Allowed.ShouldBeFalse();
        WorkerPolicy.EvaluateReviewer(PermissionRequests.Url("https://api.nuget.org")).Allowed.ShouldBeFalse();
    }

    [Fact]
    public void Managed_settings_block_push_and_rm_rf()
    {
        var settings = WorkerPolicy.CreateManagedSettings();

        settings.Permissions!.Deny!.ShouldBe(["shell(rm -rf*)", "shell(git push*)"]);
    }

    [Fact]
    public void Sandbox_writes_only_in_service_directory_and_network_via_proxy()
    {
        var sandbox = Policy.CreateSandbox("http://p4-proxy:3128");

        sandbox.Enabled.ShouldBeTrue();
        sandbox.UserPolicy!.Filesystem!.ReadwritePaths!.ShouldBe(["/work/repo/services/catalog"]);
        sandbox.UserPolicy.Filesystem.DeniedPaths!.ShouldContain("/run/secrets");
        sandbox.UserPolicy.Filesystem.ReadonlyPaths!.ShouldContain("/opt/toolchains");
        sandbox.UserPolicy.Network!.AllowedHosts!.ShouldBe(["packagefeedproxy.microsoft.io", "*.pkgs.visualstudio.com", "*.vsblob.vsassets.io", "github.com"]);
        sandbox.UserPolicy.Network.AllowLocalNetwork.ShouldBe(false);
        sandbox.UserPolicy.Network.Proxy!.Url.ShouldBe("http://p4-proxy:3128");
    }
}
