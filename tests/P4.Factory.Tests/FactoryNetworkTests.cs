using AzureClub.P4.Factory;

namespace AzureClub.P4.Factory.Tests;

public sealed class FactoryNetworkTests
{
    private static FactoryNetwork Network(FakePodman podman, FactoryOptions? options = null) =>
        new(podman, options ?? new FactoryOptions(), srcDirectory: "C:\\repo\\src\\P4.Worker", proxyDirectory: "C:\\repo\\infra\\p4\\proxy");

    [Fact]
    public async Task From_scratch_creates_internal_network_builds_images_and_starts_proxy_on_both_networks()
    {
        var podman = new FakePodman()
            .Respond("network exists", 1)
            .Respond("container exists", 1)
            .Respond("--entrypoint cat", 0, "# resolver\nnameserver 172.27.48.1\nsearch dns.podman\n");

        await Network(podman).EnsureAsync();

        var commands = podman.Commands;
        commands.ShouldContain("network create --internal fabryka-net");
        commands.ShouldContain(p => p.StartsWith("build -t contoso/copilot-worker ") && p.EndsWith("P4.Worker"));
        commands.ShouldContain(p => p.StartsWith("build -t contoso/fabryka-proxy ") && p.EndsWith("proxy"));
        var run = commands.Single(p => p.StartsWith("run -d --name p4-proxy"));
        run.ShouldContain("--network fabryka-net");
        run.ShouldContain("--network podman");
        run.ShouldContain("--dns 172.27.48.1");
        // squid dostaje resolver jawnie: DNS sieci --internal odpowiada NXDOMAIN, a kolejność w resolv.conf nie jest stała
        run.ShouldContain("-e P4_DNS=172.27.48.1");
        run.ShouldEndWith("contoso/fabryka-proxy");
    }

    [Fact]
    public async Task When_everything_exists_and_proxy_from_current_image_runs_only_refreshes_images_from_cache()
    {
        var podman = new FakePodman()
            .Respond("network exists", 0)
            .Respond("container exists", 0)
            .Respond("inspect --format {{.Image}} p4-proxy", 0, "sha256:aaa\n")
            .Respond("image inspect --format {{.Id}} contoso/fabryka-proxy", 0, "sha256:aaa\n")
            .Respond("inspect --format {{.State.Running}} p4-proxy", 0, "true");

        await Network(podman).EnsureAsync();

        podman.Commands.Count(p => p.StartsWith("build -t ")).ShouldBe(2);
        podman.Commands.ShouldNotContain(p => p.StartsWith("network create") || p.StartsWith("run ") || p.StartsWith("start ") || p.StartsWith("rm "));
    }

    [Fact]
    public async Task Proxy_from_older_image_is_recreated()
    {
        var podman = new FakePodman()
            .Respond("network exists", 0)
            .Respond("container exists", 0)
            .Respond("inspect --format {{.Image}} p4-proxy", 0, "sha256:stary\n")
            .Respond("image inspect --format {{.Id}} contoso/fabryka-proxy", 0, "sha256:nowy\n")
            .Respond("--entrypoint cat", 0, "nameserver 172.27.48.1\n");

        await Network(podman).EnsureAsync();

        var commands = podman.Commands.ToList();
        var removal = commands.IndexOf("rm -f p4-proxy");
        removal.ShouldBeGreaterThanOrEqualTo(0);
        commands.FindIndex(p => p.StartsWith("run -d --name p4-proxy") && p.Contains("-e P4_DNS=172.27.48.1")).ShouldBeGreaterThan(removal);
    }

    [Fact]
    public async Task Stopped_proxy_is_restarted()
    {
        var podman = new FakePodman()
            .Respond("network exists", 0)
            .Respond("container exists", 0)
            .Respond("inspect --format {{.Image}} p4-proxy", 0, "sha256:aaa")
            .Respond("image inspect --format {{.Id}} contoso/fabryka-proxy", 0, "sha256:aaa")
            .Respond("inspect --format {{.State.Running}} p4-proxy", 0, "false");

        await Network(podman).EnsureAsync();

        podman.Commands.ShouldContain("start p4-proxy");
    }

    [Fact]
    public async Task Missing_resolver_in_podman_network_is_readable_error()
    {
        var podman = new FakePodman()
            .Respond("network exists", 0)
            .Respond("container exists", 1)
            .Respond("--entrypoint cat", 0, "# pusty plik");

        var error = await Should.ThrowAsync<InvalidOperationException>(() => Network(podman).EnsureAsync());

        error.Message.ShouldContain("resolver");
    }

    [Fact]
    public async Task Podman_error_contains_command_and_output()
    {
        var podman = new FakePodman()
            .Respond("network exists", 1)
            .Respond("network create", 125, "", "Error: cos poszlo nie tak");

        var error = await Should.ThrowAsync<InvalidOperationException>(() => Network(podman).EnsureAsync());

        error.Message.ShouldContain("network create --internal fabryka-net");
        error.Message.ShouldContain("cos poszlo nie tak");
    }

    [Fact]
    public async Task Cleanup_removes_containers_and_network_without_error_when_missing()
    {
        var podman = new FakePodman().Respond("rm -f", 1, "", "no such container").Respond("network rm", 1);

        await Network(podman).CleanupAsync(["w-ab12", "w-ab12-relay"]);

        podman.Commands.ShouldContain("rm -f w-ab12 w-ab12-relay p4-proxy");
        podman.Commands.ShouldContain("network rm fabryka-net");
    }

    [Fact]
    public async Task Cleanup_all_removes_only_worker_containers_proxy_and_network()
    {
        var podman = new FakePodman().Respond("ps -a", 0, "w-ab12\nw-ab12-relay\naspire-dashboard\nw-zzzz\nsql-thwgbdaa\nw-0f9e\n");

        await Network(podman).CleanupAllAsync();

        podman.Commands.ShouldContain("rm -f w-ab12 w-ab12-relay w-0f9e p4-proxy");
        podman.Commands.ShouldContain("network rm fabryka-net");
    }
}
