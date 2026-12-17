using AzureClub.Shared;
using AzureClub.Tickets;
using AzureClub.Tickets.Ahp;
using AzureClub.Tickets.Data;
using AzureClub.Tickets.Endpoints;
using AzureClub.Tickets.Storage;
using AzureClub.Tickets.Sessions;
using Azure.Storage.Blobs;

// Własne przełączniki: --port N (adres instancji) i --ahp (ta instancja publikuje też host AHP dla konsultanta L2).
var (port, ahp, remaining) = InstanceArguments.Parse(args);

var builder = WebApplication.CreateBuilder(remaining);
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: false);
if (port is not null) builder.WebHost.UseUrls($"http://localhost:{port}");

var appOptions = AppOptions.Load(builder.Configuration);
var p3 = P3Options.Load(builder.Configuration);
if (ahp) p3.Ahp.Enabled = true;

// Każda instancja ma własny katalog roboczy runtime; stan sesji NIE leży na dysku, tylko w Azurite (sessionFs).
appOptions.Model.DataDirectory ??= Repo.Out("p3", $"runtime-{port?.ToString() ?? "domyslny"}");
if (port is not null) appOptions.Telemetry.ServiceName += $"-{port}";

builder.Services.AddSingleton(appOptions);
builder.Services.AddSingleton(p3);
builder.Services.AddSingleton(_ => ShopData.Load());
builder.Services.AddSingleton(_ => new SqliteDatabase(p3.SqlitePathOrDefault));
builder.Services.AddSingleton<SessionOwners>();
builder.Services.AddSingleton<ReturnsRegistry>();
builder.Services.AddSingleton<Escalations>();
builder.Services.AddSingleton<Notes>();
builder.Services.AddSingleton<EventStream>();
builder.Services.AddSingleton(_ => new ConsentBroker(TimeSpan.FromSeconds(p3.Consent.TimeoutSeconds)));
builder.Services.AddSingleton(_ => new BlobContainerClient(p3.Blob.ConnectionString, p3.Blob.Container));
builder.Services.AddSingleton<CopilotSessionRuntime>();
builder.Services.AddSingleton<ISessionRuntime>(sp => sp.GetRequiredService<CopilotSessionRuntime>());
builder.Services.AddRazorPages();

if (p3.Ahp.Enabled)
{
    p3.Ahp.FillMissingTokens(AhpServer.RandomToken);
    builder.Services.AddSingleton(_ => new AhpAuthentication(p3.Ahp.Token!, TimeSpan.FromMinutes(p3.Ahp.ValidityMinutes), TimeProvider.System));
    builder.Services.AddSingleton(sp => new AhpSessionConfiguration(
        sp.GetRequiredService<Notes>(), sp.GetRequiredService<Escalations>(), appOptions.Model.Name, Prompts.Load("konsultant-l2")));
    builder.Services.AddSingleton<AhpServer>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<AhpServer>());
}

var telemetry = Telemetry.Start(appOptions.Telemetry);

var app = builder.Build();
app.Lifetime.ApplicationStopping.Register(telemetry.Dispose);

app.UseStaticFiles();
app.MapRazorPages();
app.MapSessionEndpoints();
app.Run();

public partial class Program;
