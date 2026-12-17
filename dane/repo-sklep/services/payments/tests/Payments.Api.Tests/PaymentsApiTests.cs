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
        var response = await _client.PostAsJsonAsync("/platnosci", new NewPayment("ZAM-000004", 12001m, "PLN", "karta"));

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