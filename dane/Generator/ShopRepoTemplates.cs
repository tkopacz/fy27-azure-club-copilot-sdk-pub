using System.Globalization;

namespace AzureClub.Generator;

/// <summary>Opis jednej usługi repozytorium demonstracyjnego contoso-sklep.</summary>
internal sealed record ShopRepoService(string Folder, string Name, string Description);

/// <summary>Parametry losowane z ziarna (te same przy każdym uruchomieniu z tym samym ziarnem).</summary>
internal sealed record ShopRepoParameters(
    IReadOnlyList<ShopRepoProduct> Products,
    int MaxCartQuantity,
    int MaxPaymentAmount);

internal sealed record ShopRepoProduct(int Id, string Name, string Category, decimal Price, int Stock);

/// <summary>Teksty plików czterech usług ASP.NET Core minimal API. Usługi nie mają wspólnego kodu: każda dostaje własną kopię.</summary>
internal static class ShopRepoTemplates
{
    // Wersje przypięte w usługach; plik src/P4.Worker/warmup/Warmup.csproj rozgrzewa cache NuGet tymi samymi wersjami.
    public const string MvcTestingVersion = "10.0.16";
    public const string TestSdkVersion = "18.13.0";
    public const string XunitVersion = "2.9.3";
    public const string XunitRunnerVersion = "3.1.5";

    private static readonly (string Category, string[] Names)[] ProductNames =
    [
        ("biuro", ["Zeszyt A5", "Długopis żelowy", "Segregator", "Zszywacz", "Marker permanentny", "Notes samoprzylepny"]),
        ("dom", ["Kubek ceramiczny", "Lampka biurkowa", "Koc bawełniany", "Świeca zapachowa", "Pojemnik na lunch", "Termos"]),
        ("elektronika", ["Słuchawki bezprzewodowe", "Ładowarka USB-C", "Mysz bezprzewodowa", "Klawiatura", "Kabel HDMI", "Hub USB"]),
    ];

    public static ShopRepoParameters Draw(Random random)
    {
        var all = ProductNames.SelectMany(k => k.Names.Select(n => (k.Category, Name: n))).ToList();
        for (var i = all.Count - 1; i > 0; i--)
        {
            var j = random.Next(i + 1);
            (all[i], all[j]) = (all[j], all[i]);
        }

        var products = all.Take(10)
            .Select((p, index) => new ShopRepoProduct(index + 1, p.Name, p.Category, random.Next(1299, 39999) / 100m, random.Next(0, 120)))
            .ToList();
        return new ShopRepoParameters(products, random.Next(10, 50), random.Next(4, 21) * 1000);
    }

    private static string Inv(decimal number) => number.ToString(CultureInfo.InvariantCulture);

    public static string Readme(IReadOnlyList<ShopRepoService> services) =>
        $"""
        # contoso-sklep

        Repozytorium demonstracyjne (dane syntetyczne) dla przykładu „Fabryka poprawek”: cztery niezależne usługi
        ASP.NET Core minimal API. Każda usługa leży w osobnym katalogu `services/<usluga>`, ma własne testy,
        własne pliki konfiguracji budowania i własny workflow GitHub Actions. Usługi nie dzielą kodu.

        | Usługa | Opis |
        |---|---|
        {string.Join("\n", services.Select(u => $"| `services/{u.Folder}` | {u.Description} |"))}

        Testy usługi: `cd services/<usluga> && dotnet test`.
        """;

    public static string GitIgnore() =>
        """
        bin/
        obj/
        TestResults/
        *.user
        .vs/
        """;

    public static string Workflow(ShopRepoService u) =>
        $$"""
        name: {{u.Folder}}

        on:
          push:
            branches: [main]
            paths:
              - 'services/{{u.Folder}}/**'
              - '.github/workflows/{{u.Folder}}.yml'
          pull_request:
            paths:
              - 'services/{{u.Folder}}/**'
              - '.github/workflows/{{u.Folder}}.yml'

        jobs:
          tests:
            runs-on: ubuntu-latest
            defaults:
              run:
                working-directory: services/{{u.Folder}}
            steps:
              - uses: actions/checkout@v4
              - uses: actions/setup-dotnet@v4
                with:
                  dotnet-version: 10.0.x
              - run: dotnet test --configuration Release
        """;

    public static string ServiceReadme(ShopRepoService u) =>
        $"""
        # {u.Folder}

        {u.Description}

        - `src/{u.Name}.Api` — usługa (minimal API),
        - `tests/{u.Name}.Api.Tests` — testy integracyjne (`WebApplicationFactory`),
        - testy: `dotnet test` w tym katalogu.
        """;

    public static string Solution(ShopRepoService u) =>
        $"""
        <Solution>
          <Folder Name="/src/">
            <Project Path="src/{u.Name}.Api/{u.Name}.Api.csproj" />
          </Folder>
          <Folder Name="/tests/">
            <Project Path="tests/{u.Name}.Api.Tests/{u.Name}.Api.Tests.csproj" />
          </Folder>
        </Solution>
        """;

    public static string DirectoryBuildProps() =>
        """
        <Project>
          <PropertyGroup>
            <TargetFramework>net10.0</TargetFramework>
            <LangVersion>latest</LangVersion>
            <Nullable>enable</Nullable>
            <ImplicitUsings>enable</ImplicitUsings>
          </PropertyGroup>
          <PropertyGroup Condition="$(MSBuildProjectName.EndsWith('.Tests'))">
            <IsPackable>false</IsPackable>
            <IsTestProject>true</IsTestProject>
          </PropertyGroup>
        </Project>
        """;

    public static string DirectoryPackagesProps() =>
        $"""
        <Project>
          <PropertyGroup>
            <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
          </PropertyGroup>
          <ItemGroup>
            <PackageVersion Include="Microsoft.AspNetCore.Mvc.Testing" Version="{MvcTestingVersion}" />
            <PackageVersion Include="Microsoft.NET.Test.Sdk" Version="{TestSdkVersion}" />
            <PackageVersion Include="xunit" Version="{XunitVersion}" />
            <PackageVersion Include="xunit.runner.visualstudio" Version="{XunitRunnerVersion}" />
          </ItemGroup>
        </Project>
        """;

    public static string ServiceCsproj(ShopRepoService u) =>
        $"""
        <Project Sdk="Microsoft.NET.Sdk.Web">
          <PropertyGroup>
            <RootNamespace>Contoso.Shop.{u.Name}</RootNamespace>
          </PropertyGroup>
        </Project>
        """;

    public static string TestsCsproj(ShopRepoService u) =>
        $"""
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <RootNamespace>Contoso.Shop.{u.Name}.Tests</RootNamespace>
          </PropertyGroup>
          <ItemGroup>
            <PackageReference Include="Microsoft.AspNetCore.Mvc.Testing" />
            <PackageReference Include="Microsoft.NET.Test.Sdk" />
            <PackageReference Include="xunit" />
            <PackageReference Include="xunit.runner.visualstudio" />
          </ItemGroup>
          <ItemGroup>
            <ProjectReference Include="..\..\src\{u.Name}.Api\{u.Name}.Api.csproj" />
          </ItemGroup>
        </Project>
        """;

    public static string Program(ShopRepoService u, string registrations) =>
        $$"""
        using Contoso.Shop.{{u.Name}};

        var builder = WebApplication.CreateBuilder(args);
        {{registrations}}

        var app = builder.Build();

        app.Map{{u.Name}}();

        app.Run();

        public partial class Program
        {
        }
        """;

    // ---------------------------------------------------------------- catalog

    public static string CatalogModels() =>
        """
        using System.Text.Json.Serialization;

        namespace Contoso.Shop.Catalog;

        // Klucze JSON zostają po polsku: to kontrakt API usługi.
        public sealed record Product(
            int Id,
            [property: JsonPropertyName("nazwa")] string Name,
            [property: JsonPropertyName("kategoria")] string Category,
            [property: JsonPropertyName("cena")] decimal Price,
            [property: JsonPropertyName("stan")] int Stock);
        """;

    public static string CatalogData(ShopRepoParameters p)
    {
        var rows = string.Join("\n", p.Products.Select(x => $"        new({x.Id}, \"{x.Name}\", \"{x.Category}\", {Inv(x.Price)}m, {x.Stock}),"));
        return $$"""
            namespace Contoso.Shop.Catalog;

            internal static class ProductData
            {
                public static readonly IReadOnlyList<Product> All =
                [
            {{rows}}
                ];
            }
            """;
    }

    public static string CatalogStore() =>
        """
        namespace Contoso.Shop.Catalog;

        public sealed class ProductStore
        {
            public IReadOnlyList<Product> List(string? category) =>
                string.IsNullOrWhiteSpace(category)
                    ? ProductData.All
                    : ProductData.All.Where(p => string.Equals(p.Category, category, StringComparison.OrdinalIgnoreCase)).ToList();

            public Product? Find(int id) => ProductData.All.FirstOrDefault(p => p.Id == id);
        }
        """;

    public static string CatalogEndpoints() =>
        """
        using Microsoft.AspNetCore.Mvc;

        namespace Contoso.Shop.Catalog;

        public static class CatalogEndpoints
        {
            public static IEndpointRouteBuilder MapCatalog(this IEndpointRouteBuilder routes)
            {
                routes.MapGet("/zdrowie", () => Results.Ok(new { status = "ok", usluga = "katalog" }));

                var group = routes.MapGroup("/produkty");
                group.MapGet("", ([FromQuery(Name = "kategoria")] string? category, ProductStore store) => Results.Ok(store.List(category)));
                group.MapGet("/{id:int}", (int id, ProductStore store) =>
                    store.Find(id) is { } product ? Results.Ok(product) : Results.NotFound());
                return routes;
            }
        }
        """;

    public static string CatalogTests() =>
        """
        using System.Net;
        using System.Net.Http.Json;
        using Microsoft.AspNetCore.Mvc.Testing;
        using Xunit;

        namespace Contoso.Shop.Catalog.Tests;

        public sealed class CatalogApiTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
        {
            private readonly HttpClient _client = factory.CreateClient();

            [Fact]
            public async Task Health_returns_ok()
            {
                var response = await _client.GetAsync("/zdrowie");

                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            }

            [Fact]
            public async Task Product_list_is_not_empty()
            {
                var products = await _client.GetFromJsonAsync<List<Product>>("/produkty");

                Assert.NotNull(products);
                Assert.True(products.Count >= 5);
            }

            [Fact]
            public async Task Product_with_known_id_is_returned()
            {
                var products = await _client.GetFromJsonAsync<List<Product>>("/produkty");
                var first = products![0];

                var product = await _client.GetFromJsonAsync<Product>($"/produkty/{first.Id}");

                Assert.Equal(first.Name, product!.Name);
            }

            [Fact]
            public async Task Unknown_product_returns_404()
            {
                var response = await _client.GetAsync("/produkty/999999");

                Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            }

            [Fact]
            public async Task Category_filter_returns_only_that_category()
            {
                var all = await _client.GetFromJsonAsync<List<Product>>("/produkty");
                var category = all![0].Category;

                var filtered = await _client.GetFromJsonAsync<List<Product>>($"/produkty?kategoria={category}");

                Assert.NotEmpty(filtered!);
                Assert.All(filtered!, p => Assert.Equal(category, p.Category));
            }
        }
        """;

    // ------------------------------------------------------------------- cart

    public static string CartModels() =>
        """
        using System.Text.Json.Serialization;

        namespace Contoso.Shop.Cart;

        // Klucze JSON zostają po polsku: to kontrakt API usługi.
        public sealed record CartItem(
            [property: JsonPropertyName("produktId")] int ProductId,
            [property: JsonPropertyName("ilosc")] int Quantity);

        public sealed record Cart(
            Guid Id,
            [property: JsonPropertyName("pozycje")] IReadOnlyList<CartItem> Items);

        public sealed record AddItemRequest(
            [property: JsonPropertyName("produktId")] int ProductId,
            [property: JsonPropertyName("ilosc")] int Quantity);
        """;

    public static string CartStore(ShopRepoParameters p) =>
        $$"""
        namespace Contoso.Shop.Cart;

        public sealed class CartStore
        {
            public const int MaxQuantity = {{p.MaxCartQuantity}};

            private readonly Dictionary<Guid, Cart> _carts = [];
            private readonly Lock _lock = new();

            public Cart Create()
            {
                var cart = new Cart(Guid.NewGuid(), []);
                lock (_lock)
                {
                    _carts[cart.Id] = cart;
                }
                return cart;
            }

            public Cart? Get(Guid id)
            {
                lock (_lock)
                {
                    return _carts.GetValueOrDefault(id);
                }
            }

            /// <returns>Zaktualizowany koszyk; null, gdy koszyk nie istnieje; błąd, gdy ilość przekracza limit.</returns>
            public (Cart? Cart, string? Error) Add(Guid id, int productId, int quantity)
            {
                lock (_lock)
                {
                    if (!_carts.TryGetValue(id, out var cart))
                        return (null, null);

                    var items = cart.Items.ToList();
                    var index = items.FindIndex(x => x.ProductId == productId);
                    var total = quantity + (index >= 0 ? items[index].Quantity : 0);
                    if (total > MaxQuantity)
                        return (cart, $"Maksymalna ilość jednego produktu to {MaxQuantity}.");

                    if (index >= 0)
                        items[index] = items[index] with { Quantity = total };
                    else
                        items.Add(new CartItem(productId, quantity));

                    var updated = cart with { Items = items };
                    _carts[id] = updated;
                    return (updated, null);
                }
            }
        }
        """;

    public static string CartEndpoints() =>
        """
        namespace Contoso.Shop.Cart;

        public static class CartEndpoints
        {
            public static IEndpointRouteBuilder MapCart(this IEndpointRouteBuilder routes)
            {
                routes.MapGet("/zdrowie", () => Results.Ok(new { status = "ok", usluga = "koszyk" }));

                var group = routes.MapGroup("/koszyki");
                group.MapPost("", (CartStore store) =>
                {
                    var cart = store.Create();
                    return Results.Created($"/koszyki/{cart.Id}", cart);
                });
                group.MapGet("/{id:guid}", (Guid id, CartStore store) =>
                    store.Get(id) is { } cart ? Results.Ok(cart) : Results.NotFound());
                group.MapPost("/{id:guid}/pozycje", (Guid id, AddItemRequest request, CartStore store) =>
                {
                    if (request.ProductId <= 0 || request.Quantity <= 0)
                        return Results.BadRequest(new { blad = "Produkt i ilość muszą być dodatnie." });

                    var (cart, error) = store.Add(id, request.ProductId, request.Quantity);
                    if (cart is null)
                        return Results.NotFound();
                    return error is null ? Results.Ok(cart) : Results.BadRequest(new { blad = error });
                });
                return routes;
            }
        }
        """;

    public static string CartTests(ShopRepoParameters p) =>
        $$"""
        using System.Net;
        using System.Net.Http.Json;
        using Microsoft.AspNetCore.Mvc.Testing;
        using Xunit;

        namespace Contoso.Shop.Cart.Tests;

        public sealed class CartApiTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
        {
            private readonly HttpClient _client = factory.CreateClient();

            private async Task<Cart> CreateCartAsync()
            {
                var response = await _client.PostAsync("/koszyki", null);
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                return (await response.Content.ReadFromJsonAsync<Cart>())!;
            }

            [Fact]
            public async Task Health_returns_ok()
            {
                var response = await _client.GetAsync("/zdrowie");

                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            }

            [Fact]
            public async Task New_cart_is_empty()
            {
                var cart = await CreateCartAsync();

                Assert.Empty(cart.Items);
            }

            [Fact]
            public async Task Adding_item_sums_quantities()
            {
                var cart = await CreateCartAsync();

                await _client.PostAsJsonAsync($"/koszyki/{cart.Id}/pozycje", new AddItemRequest(3, 2));
                var response = await _client.PostAsJsonAsync($"/koszyki/{cart.Id}/pozycje", new AddItemRequest(3, 1));
                var result = await response.Content.ReadFromJsonAsync<Cart>();

                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.Equal(3, Assert.Single(result!.Items).Quantity);
            }

            [Fact]
            public async Task Non_positive_quantity_returns_400()
            {
                var cart = await CreateCartAsync();

                var response = await _client.PostAsJsonAsync($"/koszyki/{cart.Id}/pozycje", new AddItemRequest(1, 0));

                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            }

            [Fact]
            public async Task Quantity_over_limit_returns_400()
            {
                var cart = await CreateCartAsync();

                var response = await _client.PostAsJsonAsync($"/koszyki/{cart.Id}/pozycje", new AddItemRequest(1, {{p.MaxCartQuantity + 1}}));

                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            }

            [Fact]
            public async Task Unknown_cart_returns_404()
            {
                var response = await _client.GetAsync($"/koszyki/{Guid.NewGuid()}");

                Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            }
        }
        """;

    // ----------------------------------------------------------------- orders

    public static string OrdersModels() =>
        """
        using System.Text.Json.Serialization;

        namespace Contoso.Shop.Orders;

        // Klucze JSON zostają po polsku: to kontrakt API usługi.
        public sealed record OrderItem(
            [property: JsonPropertyName("produktId")] int ProductId,
            [property: JsonPropertyName("ilosc")] int Quantity,
            [property: JsonPropertyName("cena")] decimal Price);

        public sealed record NewOrder(
            [property: JsonPropertyName("klientId")] string CustomerId,
            [property: JsonPropertyName("pozycje")] IReadOnlyList<OrderItem> Items);

        public sealed record Order(
            [property: JsonPropertyName("numer")] string Number,
            [property: JsonPropertyName("klientId")] string CustomerId,
            [property: JsonPropertyName("pozycje")] IReadOnlyList<OrderItem> Items,
            [property: JsonPropertyName("suma")] decimal Total,
            [property: JsonPropertyName("utworzoneUtc")] DateTimeOffset CreatedUtc);
        """;

    public static string OrderStore() =>
        """
        namespace Contoso.Shop.Orders;

        public sealed class OrderStore(TimeProvider clock)
        {
            private readonly Dictionary<string, Order> _orders = [];
            private readonly Lock _lock = new();

            public Order Create(NewOrder newOrder)
            {
                lock (_lock)
                {
                    var number = $"ZAM-{_orders.Count + 1:D6}";
                    var total = newOrder.Items.Sum(p => p.Price * p.Quantity);
                    var order = new Order(number, newOrder.CustomerId, newOrder.Items, total, clock.GetUtcNow());
                    _orders[number] = order;
                    return order;
                }
            }

            public Order? Get(string number)
            {
                lock (_lock)
                {
                    return _orders.GetValueOrDefault(number);
                }
            }

            public IReadOnlyList<Order> List(string? customerId)
            {
                lock (_lock)
                {
                    return _orders.Values
                        .Where(z => customerId is null || z.CustomerId == customerId)
                        .OrderBy(z => z.Number, StringComparer.Ordinal)
                        .ToList();
                }
            }
        }
        """;

    public static string OrdersEndpoints() =>
        """
        using Microsoft.AspNetCore.Mvc;

        namespace Contoso.Shop.Orders;

        public static class OrdersEndpoints
        {
            public static IEndpointRouteBuilder MapOrders(this IEndpointRouteBuilder routes)
            {
                routes.MapGet("/zdrowie", () => Results.Ok(new { status = "ok", usluga = "zamowienia" }));

                var group = routes.MapGroup("/zamowienia");
                group.MapPost("", (NewOrder newOrder, OrderStore store) =>
                {
                    if (string.IsNullOrWhiteSpace(newOrder.CustomerId) || newOrder.Items is not { Count: > 0 })
                        return Results.BadRequest(new { blad = "Zamówienie wymaga klienta i co najmniej jednej pozycji." });
                    if (newOrder.Items.Any(p => p.Quantity <= 0 || p.Price < 0))
                        return Results.BadRequest(new { blad = "Ilość musi być dodatnia, a cena nieujemna." });

                    var order = store.Create(newOrder);
                    return Results.Created($"/zamowienia/{order.Number}", order);
                });
                group.MapGet("/{numer}", ([FromRoute(Name = "numer")] string number, OrderStore store) =>
                    store.Get(number) is { } order ? Results.Ok(order) : Results.NotFound());
                group.MapGet("", ([FromQuery(Name = "klientId")] string? customerId, OrderStore store) => Results.Ok(store.List(customerId)));
                return routes;
            }
        }
        """;

    public static string OrdersTests() =>
        """
        using System.Net;
        using System.Net.Http.Json;
        using Microsoft.AspNetCore.Mvc.Testing;
        using Xunit;

        namespace Contoso.Shop.Orders.Tests;

        public sealed class OrdersApiTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
        {
            private readonly HttpClient _client = factory.CreateClient();

            private static NewOrder Sample() =>
                new("klient-1", [new OrderItem(1, 2, 10.50m), new OrderItem(2, 1, 4.00m)]);

            [Fact]
            public async Task Health_returns_ok()
            {
                var response = await _client.GetAsync("/zdrowie");

                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            }

            [Fact]
            public async Task Order_has_computed_total_and_number()
            {
                var response = await _client.PostAsJsonAsync("/zamowienia", Sample());
                var order = await response.Content.ReadFromJsonAsync<Order>();

                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                Assert.Equal(25.00m, order!.Total);
                Assert.StartsWith("ZAM-", order.Number);
            }

            [Fact]
            public async Task Order_without_items_returns_400()
            {
                var response = await _client.PostAsJsonAsync("/zamowienia", new NewOrder("klient-1", []));

                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            }

            [Fact]
            public async Task Order_can_be_fetched_by_number()
            {
                var created = await (await _client.PostAsJsonAsync("/zamowienia", Sample())).Content.ReadFromJsonAsync<Order>();

                var fetched = await _client.GetFromJsonAsync<Order>($"/zamowienia/{created!.Number}");

                Assert.Equal(created.Total, fetched!.Total);
            }

            [Fact]
            public async Task Unknown_order_returns_404()
            {
                var response = await _client.GetAsync("/zamowienia/ZAM-999999");

                Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            }
        }
        """;

    // --------------------------------------------------------------- payments

    public static string PaymentsModels() =>
        """
        using System.Text.Json.Serialization;

        namespace Contoso.Shop.Payments;

        // Klucze JSON zostają po polsku: to kontrakt API usługi.
        public sealed record NewPayment(
            [property: JsonPropertyName("numerZamowienia")] string OrderNumber,
            [property: JsonPropertyName("kwota")] decimal Amount,
            [property: JsonPropertyName("waluta")] string Currency,
            [property: JsonPropertyName("metoda")] string Method);

        public sealed record Payment(
            Guid Id,
            [property: JsonPropertyName("numerZamowienia")] string OrderNumber,
            [property: JsonPropertyName("kwota")] decimal Amount,
            [property: JsonPropertyName("waluta")] string Currency,
            [property: JsonPropertyName("metoda")] string Method,
            string Status);
        """;

    public static string PaymentStore(ShopRepoParameters p) =>
        $$"""
        namespace Contoso.Shop.Payments;

        public sealed class PaymentStore
        {
            public const decimal MaxAmount = {{p.MaxPaymentAmount}}m;

            private static readonly string[] Methods = ["karta", "blik", "przelew"];

            private readonly Dictionary<Guid, Payment> _payments = [];
            private readonly Lock _lock = new();

            /// <returns>Opis błędu walidacji albo null, gdy żądanie jest poprawne.</returns>
            public static string? Validate(NewPayment payment)
            {
                if (string.IsNullOrWhiteSpace(payment.OrderNumber))
                    return "Brak numeru zamówienia.";
                if (payment.Amount <= 0 || payment.Amount > MaxAmount)
                    return $"Kwota musi być dodatnia i nie większa niż {MaxAmount}.";
                if (payment.Currency != "PLN")
                    return "Obsługiwana jest wyłącznie waluta PLN.";
                if (!Methods.Contains(payment.Method))
                    return "Nieznana metoda płatności.";
                return null;
            }

            public Payment Register(NewPayment newPayment)
            {
                var status = newPayment.Method == "przelew" ? "oczekuje" : "zaksiegowana";
                var payment = new Payment(Guid.NewGuid(), newPayment.OrderNumber, newPayment.Amount, newPayment.Currency, newPayment.Method, status);
                lock (_lock)
                {
                    _payments[payment.Id] = payment;
                }
                return payment;
            }

            public Payment? Get(Guid id)
            {
                lock (_lock)
                {
                    return _payments.GetValueOrDefault(id);
                }
            }
        }
        """;

    public static string PaymentsEndpoints() =>
        """
        namespace Contoso.Shop.Payments;

        public static class PaymentsEndpoints
        {
            public static IEndpointRouteBuilder MapPayments(this IEndpointRouteBuilder routes)
            {
                routes.MapGet("/zdrowie", () => Results.Ok(new { status = "ok", usluga = "platnosci" }));

                var group = routes.MapGroup("/platnosci");
                group.MapPost("", (NewPayment newPayment, PaymentStore store) =>
                {
                    if (PaymentStore.Validate(newPayment) is { } error)
                        return Results.BadRequest(new { blad = error });

                    var payment = store.Register(newPayment);
                    return Results.Created($"/platnosci/{payment.Id}", payment);
                });
                group.MapGet("/{id:guid}", (Guid id, PaymentStore store) =>
                    store.Get(id) is { } payment ? Results.Ok(payment) : Results.NotFound());
                return routes;
            }
        }
        """;

    public static string PaymentsTests(ShopRepoParameters p) =>
        $$"""
        using System.Net;
        using System.Net.Http.Json;
        using Microsoft.AspNetCore.Mvc.Testing;
        using Xunit;

        namespace Contoso.Shop.Payments.Tests;

        public sealed class PaymentsApiTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
        {
            private readonly HttpClient _client = factory.CreateClient();

            [Fact]
            public async Task Health_returns_ok()
            {
                var response = await _client.GetAsync("/zdrowie");

                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            }

            [Fact]
            public async Task Card_payment_is_posted()
            {
                var response = await _client.PostAsJsonAsync("/platnosci", new NewPayment("ZAM-000001", 49.99m, "PLN", "karta"));
                var payment = await response.Content.ReadFromJsonAsync<Payment>();

                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                Assert.Equal("zaksiegowana", payment!.Status);
            }

            [Fact]
            public async Task Bank_transfer_awaits_posting()
            {
                var response = await _client.PostAsJsonAsync("/platnosci", new NewPayment("ZAM-000002", 120m, "PLN", "przelew"));
                var payment = await response.Content.ReadFromJsonAsync<Payment>();

                Assert.Equal("oczekuje", payment!.Status);
            }

            [Fact]
            public async Task Non_positive_amount_returns_400()
            {
                var response = await _client.PostAsJsonAsync("/platnosci", new NewPayment("ZAM-000003", 0m, "PLN", "karta"));

                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            }

            [Fact]
            public async Task Amount_over_limit_returns_400()
            {
                var response = await _client.PostAsJsonAsync("/platnosci", new NewPayment("ZAM-000004", {{p.MaxPaymentAmount + 1}}m, "PLN", "karta"));

                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            }

            [Fact]
            public async Task Foreign_currency_returns_400()
            {
                var response = await _client.PostAsJsonAsync("/platnosci", new NewPayment("ZAM-000005", 10m, "EUR", "karta"));

                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            }

            [Fact]
            public async Task Payment_can_be_fetched_by_id()
            {
                var created = await (await _client.PostAsJsonAsync("/platnosci", new NewPayment("ZAM-000006", 10m, "PLN", "blik")))
                    .Content.ReadFromJsonAsync<Payment>();

                var fetched = await _client.GetFromJsonAsync<Payment>($"/platnosci/{created!.Id}");

                Assert.Equal(created.Id, fetched!.Id);
            }
        }
        """;
}
