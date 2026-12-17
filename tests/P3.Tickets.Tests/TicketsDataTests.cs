using AzureClub.Generator;
using AzureClub.Shared;
using AzureClub.Tickets.Data;

namespace P3.Tickets.Tests;

public class TicketsDataTests
{
    [Fact]
    public void Generator_is_deterministic_and_committed_files_are_its_output()
    {
        var outputDirectory = Path.Combine(Repo.Out("testy-p3"), Guid.NewGuid().ToString("N"));
        try
        {
            TicketsData.Generate(new GeneratorContext(20261217, outputDirectory));

            foreach (var file in new[] { "klienci.json", "zamowienia.json", "baza-wiedzy.json", "konsultanci.json" })
            {
                var generated = File.ReadAllBytes(Path.Combine(outputDirectory, "zgloszenia", file));
                var committed = File.ReadAllBytes(Repo.Data("zgloszenia", file));
                generated.ShouldBe(committed, $"{file} powinien być wynikiem generatora z ziarnem 20261217");
            }
        }
        finally
        {
            if (Directory.Exists(outputDirectory)) Directory.Delete(outputDirectory, recursive: true);
        }
    }

    [Fact]
    public void Data_contains_customers_orders_and_knowledge_base_from_example_description()
    {
        var data = ShopData.Load();

        data.Customers.Select(k => k.Id).ShouldBe(["anna", "piotr"], ignoreOrder: true);
        data.Customers.ShouldAllBe(k => k.Email.EndsWith("@example.com", StringComparison.Ordinal));
        data.Orders.Where(z => z.CustomerId == "anna").Select(z => z.Id).ShouldBe([4711, 4712], ignoreOrder: true);
        data.Orders.Where(z => z.CustomerId == "piotr").Select(z => z.Id).ShouldBe([5120]);
        data.KnowledgeBase.Count.ShouldBe(10);
        data.Consultants.ShouldContain(k => k.Id == "konsultant-l2");
    }

    [Fact]
    public void Consultants_file_contains_no_real_ahp_token()
    {
        var content = File.ReadAllText(Repo.Data("zgloszenia", "konsultanci.json"));

        content.ShouldContain("Ahp:Token");
        content.ShouldNotMatch("[0-9a-f]{32,}");
    }
}
