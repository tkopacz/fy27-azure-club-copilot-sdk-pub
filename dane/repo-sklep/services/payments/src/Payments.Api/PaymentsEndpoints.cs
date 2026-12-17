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