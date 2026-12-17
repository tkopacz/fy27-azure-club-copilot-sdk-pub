using AzureClub.P4.Factory;

namespace AzureClub.P4.Factory.Tests;

public sealed class PortPoolTests
{
    [Fact]
    public void Ports_are_allocated_from_range_start_and_released_for_reuse()
    {
        var pool = new PortPool(4321, 4323, _ => true);

        pool.Acquire().ShouldBe(4321);
        pool.Acquire().ShouldBe(4322);
        pool.Release(4321);
        pool.Acquire().ShouldBe(4321);
        pool.Acquire().ShouldBe(4323);
    }

    [Fact]
    public void Exhausted_range_is_readable_error()
    {
        var pool = new PortPool(4321, 4321, _ => true);
        pool.Acquire();

        Should.Throw<InvalidOperationException>(() => pool.Acquire()).Message.ShouldContain("4321-4321");
    }

    [Fact]
    public void Port_taken_on_host_is_skipped()
    {
        var pool = new PortPool(4321, 4323, port => port != 4321);

        pool.Acquire().ShouldBe(4322);
    }
}

public sealed class ContainerArgumentsTests
{
    private static readonly Worker Worker = new("ab12", "catalog", "dodaj nagłówki", "kontener");
    private const string GitHubToken = "ghp_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private const string ConnectionToken = "tajny-token-polaczenia-0123456789";

    [Fact]
    public void Worker_container_is_in_internal_network_with_tun_device_and_proxy()
    {
        var arguments = string.Join(' ', ContainerArguments.Create(new FactoryOptions(), Worker, "http://p4-proxy:3128"));

        arguments.ShouldStartWith("create --name w-ab12 ");
        arguments.ShouldContain("--network fabryka-net");
        arguments.ShouldContain("--device /dev/net/tun");
        arguments.ShouldContain("-e USLUGA=catalog");
        arguments.ShouldContain("-e ZADANIE_ID=ab12");
        arguments.ShouldContain("-e HTTPS_PROXY=http://p4-proxy:3128");
        arguments.ShouldContain("-e NO_PROXY=localhost,127.0.0.1");
        arguments.ShouldEndWith("contoso/copilot-worker");
    }

    [Fact]
    public void Secrets_are_passed_only_as_variable_names_never_as_argument_values()
    {
        var arguments = ContainerArguments.Create(new FactoryOptions(), Worker, "http://p4-proxy:3128");
        var environment = ContainerArguments.SecretEnvironment(ConnectionToken, GitHubToken);

        arguments.ShouldContain("COPILOT_SDK_AUTH_TOKEN");
        arguments.ShouldContain("COPILOT_CONNECTION_TOKEN");
        string.Join(' ', arguments).ShouldNotContain(GitHubToken);
        string.Join(' ', arguments).ShouldNotContain(ConnectionToken);
        environment["COPILOT_SDK_AUTH_TOKEN"].ShouldBe(GitHubToken);
        environment["COPILOT_CONNECTION_TOKEN"].ShouldBe(ConnectionToken);
    }

    [Fact]
    public void Relay_publishes_port_only_on_loopback_and_joins_both_networks()
    {
        var arguments = string.Join(' ', ContainerArguments.Relay(new FactoryOptions(), Worker, 4322));

        arguments.ShouldContain("--name w-ab12-relay");
        arguments.ShouldContain("--network fabryka-net");
        arguments.ShouldContain("--network podman");
        arguments.ShouldContain("-p 127.0.0.1:4322:4321");
        arguments.ShouldContain("--entrypoint socat");
        arguments.ShouldEndWith("TCP-LISTEN:4321,fork,reuseaddr TCP:w-ab12:4321");
    }
}

public sealed class NetworkProbeTests
{
    private const string NuGetOrg = "https://api.nuget.org/v3/index.json";

    [Fact]
    public async Task Blocked_example_and_nuget_org_with_feed_via_proxy_passes_probe()
    {
        var podman = new FakePodman()
            .Respond("https://example.com", 56, "000", "curl: (56) CONNECT tunnel failed, response 403")
            .Respond(NuGetOrg, 56, "000", "curl: (56) CONNECT tunnel failed, response 403")
            .Respond(PackageSource.NuGetIndex, 0, "200");

        var result = await NetworkProbe.RunAsync(podman, "w-ab12");

        result.Ok.ShouldBeTrue();
        result.Description.ShouldContain("example.com zablokowane");
        result.Description.ShouldContain("api.nuget.org zablokowane");
        result.Description.ShouldContain("packagefeedproxy.microsoft.io: 200");
        podman.Commands.ShouldContain(p => p.StartsWith("exec w-ab12 curl") && p.Contains("-m 5") && p.EndsWith("https://example.com"));
    }

    [Fact]
    public async Task Reachable_example_com_means_leaky_network()
    {
        var podman = new FakePodman()
            .Respond("https://example.com", 0, "200")
            .Respond(NuGetOrg, 56, "000")
            .Respond(PackageSource.NuGetIndex, 0, "200");

        var result = await NetworkProbe.RunAsync(podman, "w-ab12");

        result.Ok.ShouldBeFalse();
        result.Description.ShouldContain("example.com jest osiągalne");
    }

    [Fact]
    public async Task Reachable_api_nuget_org_means_package_proxy_can_be_bypassed()
    {
        var podman = new FakePodman()
            .Respond("https://example.com", 56, "000")
            .Respond(NuGetOrg, 0, "200")
            .Respond(PackageSource.NuGetIndex, 0, "200");

        var result = await NetworkProbe.RunAsync(podman, "w-ab12");

        result.Ok.ShouldBeFalse();
        result.Description.ShouldContain("api.nuget.org jest osiągalne");
    }

    [Fact]
    public async Task Unreachable_feed_means_broken_proxy()
    {
        var podman = new FakePodman()
            .Respond("https://example.com", 56, "000")
            .Respond(NuGetOrg, 56, "000")
            .Respond(PackageSource.NuGetIndex, 56, "000", "curl: (56) CONNECT tunnel failed, response 503");

        var result = await NetworkProbe.RunAsync(podman, "w-ab12");

        result.Ok.ShouldBeFalse();
        result.Description.ShouldContain("packagefeedproxy.microsoft.io niedostępne");
        result.Description.ShouldContain("503");
    }
}
