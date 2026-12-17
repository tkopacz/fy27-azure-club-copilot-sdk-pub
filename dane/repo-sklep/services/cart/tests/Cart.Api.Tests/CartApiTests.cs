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

        var response = await _client.PostAsJsonAsync($"/koszyki/{cart.Id}/pozycje", new AddItemRequest(1, 45));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Unknown_cart_returns_404()
    {
        var response = await _client.GetAsync($"/koszyki/{Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}