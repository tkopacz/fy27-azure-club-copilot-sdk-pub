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