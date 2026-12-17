using Contoso.Shop.Catalog;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton<ProductStore>();

var app = builder.Build();

app.MapCatalog();

app.Run();

public partial class Program
{
}