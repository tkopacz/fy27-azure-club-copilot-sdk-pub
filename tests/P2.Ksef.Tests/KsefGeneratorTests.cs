using AzureClub.Generator;
using AzureClub.Shared;

namespace P2.Ksef.Tests;

public class KsefGeneratorTests
{
    private const int Seed = 20261217;

    internal static string Generate(string subdirectory)
    {
        var directory = Repo.Out("testy", subdirectory);
        if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        KsefData.Generate(new GeneratorContext(Seed, directory));
        return Path.Combine(directory, "ksef");
    }

    private static Dictionary<string, byte[]> Files(string directory) =>
        Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .ToDictionary(p => Path.GetRelativePath(directory, p).Replace('\\', '/'), File.ReadAllBytes);

    [Fact]
    public void Two_runs_produce_identical_bytes()
    {
        var first = Files(Generate("ksef-a"));
        var second = Files(Generate("ksef-b"));

        first.Keys.OrderBy(k => k).ShouldBe(second.Keys.OrderBy(k => k));
        foreach (var (name, bytes) in first)
            bytes.ShouldBe(second[name], $"plik {name} różni się między uruchomieniami");
    }

    [Fact]
    public void Repository_data_is_generator_output()
    {
        var generated = Files(Generate("ksef-repo"));
        var inRepository = Files(Repo.Data("ksef")).Where(p => p.Key is not ("README.md" or ".gitattributes")).ToDictionary();

        inRepository.Keys.OrderBy(k => k).ShouldBe(generated.Keys.OrderBy(k => k));
        foreach (var (name, bytes) in inRepository)
            bytes.ShouldBe(generated[name], $"plik {name} w dane/ksef nie jest aktualnym wynikiem generatora");
    }

    [Fact]
    public void Generator_creates_40_invoices_and_four_dictionaries()
    {
        var directory = Generate("ksef-liczby");

        Directory.GetFiles(Path.Combine(directory, "inbox"), "*.xml").Length.ShouldBe(40);
        foreach (var file in new[] { "dostawcy.csv", "historia-dekretacji.csv", "plan-kont.csv", "mpk.csv" })
            File.Exists(Path.Combine(directory, file)).ShouldBeTrue(file);
    }

    [Fact]
    public void All_nips_have_000_prefix_and_valid_checksum()
    {
        var data = KsefReferenceData.Load(Generate("ksef-nip"));

        data.Suppliers.All.ShouldNotBeEmpty();
        foreach (var supplier in data.Suppliers.All)
        {
            supplier.Nip.ShouldStartWith("000");
            SyntheticData.IsValidNip(supplier.Nip).ShouldBeTrue(supplier.Nip);
        }
        foreach (var invoice in data.LoadInbox())
        {
            invoice.Seller.Nip.ShouldStartWith("000");
            invoice.Buyer.Nip.ShouldStartWith("000");
        }
    }

    [Fact]
    public void Northwind_Logistyka_history_has_500_postings()
    {
        var data = KsefReferenceData.Load(Repo.Data("ksef"));
        var northwind = data.Suppliers.All.Single(d => d.Name.StartsWith("Northwind Logistyka", StringComparison.Ordinal));

        data.History.For(northwind.Nip).Count.ShouldBe(500);
    }
}
