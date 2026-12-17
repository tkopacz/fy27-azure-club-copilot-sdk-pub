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