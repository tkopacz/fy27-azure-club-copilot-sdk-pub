using Contoso.Shop.Cart;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton<CartStore>();

var app = builder.Build();

app.MapCart();

app.Run();

public partial class Program
{
}