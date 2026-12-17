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