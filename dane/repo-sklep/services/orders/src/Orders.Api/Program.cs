using Contoso.Shop.Orders;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<OrderStore>();

var app = builder.Build();

app.MapOrders();

app.Run();

public partial class Program
{
}