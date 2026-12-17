using System.Xml.Linq;
using AzureClub.P4.Factory;
using AzureClub.Shared;

namespace AzureClub.P4.Factory.Tests;

/// <summary>Proxy pakietów jest obowiązkowe: obraz workera, allow-lista squida i piaskownica znają tylko je, bez api.nuget.org.</summary>
public sealed class PackageSourceTests
{
    [Fact]
    public void Proxy_allow_list_passes_feed_chain_but_not_nuget_org()
    {
        var entries = File.ReadAllLines(Path.Combine(Repo.Root, "infra", "p4", "proxy", "allowed-domains.txt"))
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .ToList();

        foreach (var host in PackageSource.Hosts)
            entries.ShouldContain(host.StartsWith("*.", StringComparison.Ordinal) ? host[1..] : host);
        entries.ShouldNotContain(w => w.Contains("nuget.org", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Worker_image_has_single_package_source_and_uses_it_during_cache_warmup()
    {
        var directory = Path.Combine(Repo.Root, "src", "P4.Worker");
        var sources = XDocument.Load(Path.Combine(directory, "NuGet.Config")).Root!.Element("packageSources")!.Elements().ToList();

        sources[0].Name.LocalName.ShouldBe("clear");
        sources.Skip(1).Select(e => (string?)e.Attribute("value")).ShouldBe([PackageSource.NuGetIndex]);

        var dockerfile = File.ReadAllText(Path.Combine(directory, "Dockerfile"));
        var copy = dockerfile.IndexOf("NuGet.Config /home/worker/.nuget/NuGet/NuGet.Config", StringComparison.Ordinal);
        copy.ShouldBeGreaterThan(0);
        copy.ShouldBeLessThan(dockerfile.IndexOf("dotnet restore", StringComparison.Ordinal));
    }
}
