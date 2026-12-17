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