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