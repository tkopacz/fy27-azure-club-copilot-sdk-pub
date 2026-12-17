using Contoso.Shop.Payments;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton<PaymentStore>();

var app = builder.Build();

app.MapPayments();

app.Run();

public partial class Program
{
}