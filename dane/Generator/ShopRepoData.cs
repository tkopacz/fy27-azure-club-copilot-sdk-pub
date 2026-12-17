namespace AzureClub.Generator;

/// <summary>Zestaw danych przykładu 4 (repozytorium demonstracyjne contoso-sklep: cztery usługi ASP.NET Core).</summary>
public static class ShopRepoData
{
    private static readonly ShopRepoService[] Services =
    [
        new("catalog", "Catalog", "Lista produktów sklepu: wyszukiwanie po kategorii i podgląd produktu."),
        new("cart", "Cart", "Koszyki klientów: tworzenie koszyka i dodawanie pozycji z limitem ilości."),
        new("orders", "Orders", "Zamówienia: przyjmowanie, numeracja i podgląd zamówień klienta."),
        new("payments", "Payments", "Płatności: rejestracja i podgląd płatności za zamówienia (karta, BLIK, przelew)."),
    ];

    public static void Generate(GeneratorContext context)
    {
        var parameters = ShopRepoTemplates.Draw(context.NewRandom("repo-sklep"));
        var root = "repo-sklep";

        context.Write($"{root}/README.md", ShopRepoTemplates.Readme(Services));
        context.Write($"{root}/.gitignore", ShopRepoTemplates.GitIgnore());
        context.Write($"{root}/.gitattributes", "* text=auto eol=lf\n");

        foreach (var service in Services)
        {
            var directory = $"{root}/services/{service.Folder}";
            var api = $"{directory}/src/{service.Name}.Api";
            var tests = $"{directory}/tests/{service.Name}.Api.Tests";

            context.Write($"{root}/.github/workflows/{service.Folder}.yml", ShopRepoTemplates.Workflow(service));
            context.Write($"{directory}/README.md", ShopRepoTemplates.ServiceReadme(service));
            context.Write($"{directory}/{service.Name}.slnx", ShopRepoTemplates.Solution(service));
            context.Write($"{directory}/Directory.Build.props", ShopRepoTemplates.DirectoryBuildProps());
            context.Write($"{directory}/Directory.Packages.props", ShopRepoTemplates.DirectoryPackagesProps());
            context.Write($"{api}/{service.Name}.Api.csproj", ShopRepoTemplates.ServiceCsproj(service));
            context.Write($"{tests}/{service.Name}.Api.Tests.csproj", ShopRepoTemplates.TestsCsproj(service));

            switch (service.Folder)
            {
                case "catalog":
                    context.Write($"{api}/Program.cs", ShopRepoTemplates.Program(service, "builder.Services.AddSingleton<ProductStore>();"));
                    context.Write($"{api}/Models.cs", ShopRepoTemplates.CatalogModels());
                    context.Write($"{api}/ProductData.cs", ShopRepoTemplates.CatalogData(parameters));
                    context.Write($"{api}/ProductStore.cs", ShopRepoTemplates.CatalogStore());
                    context.Write($"{api}/CatalogEndpoints.cs", ShopRepoTemplates.CatalogEndpoints());
                    context.Write($"{tests}/CatalogApiTests.cs", ShopRepoTemplates.CatalogTests());
                    break;
                case "cart":
                    context.Write($"{api}/Program.cs", ShopRepoTemplates.Program(service, "builder.Services.AddSingleton<CartStore>();"));
                    context.Write($"{api}/Models.cs", ShopRepoTemplates.CartModels());
                    context.Write($"{api}/CartStore.cs", ShopRepoTemplates.CartStore(parameters));
                    context.Write($"{api}/CartEndpoints.cs", ShopRepoTemplates.CartEndpoints());
                    context.Write($"{tests}/CartApiTests.cs", ShopRepoTemplates.CartTests(parameters));
                    break;
                case "orders":
                    context.Write($"{api}/Program.cs", ShopRepoTemplates.Program(service,
                        "builder.Services.AddSingleton(TimeProvider.System);\nbuilder.Services.AddSingleton<OrderStore>();"));
                    context.Write($"{api}/Models.cs", ShopRepoTemplates.OrdersModels());
                    context.Write($"{api}/OrderStore.cs", ShopRepoTemplates.OrderStore());
                    context.Write($"{api}/OrdersEndpoints.cs", ShopRepoTemplates.OrdersEndpoints());
                    context.Write($"{tests}/OrdersApiTests.cs", ShopRepoTemplates.OrdersTests());
                    break;
                case "payments":
                    context.Write($"{api}/Program.cs", ShopRepoTemplates.Program(service, "builder.Services.AddSingleton<PaymentStore>();"));
                    context.Write($"{api}/Models.cs", ShopRepoTemplates.PaymentsModels());
                    context.Write($"{api}/PaymentStore.cs", ShopRepoTemplates.PaymentStore(parameters));
                    context.Write($"{api}/PaymentsEndpoints.cs", ShopRepoTemplates.PaymentsEndpoints());
                    context.Write($"{tests}/PaymentsApiTests.cs", ShopRepoTemplates.PaymentsTests(parameters));
                    break;
            }
        }
    }
}
