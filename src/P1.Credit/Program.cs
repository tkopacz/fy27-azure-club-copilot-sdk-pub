using System.Text;
using AzureClub.P1.Credit;
using Microsoft.Extensions.Configuration;
using Spectre.Console;

Console.OutputEncoding = Encoding.UTF8;

var configuration = new ConfigurationBuilder()
    .SetBasePath(AppContext.BaseDirectory)
    .AddJsonFile("appsettings.json", optional: true)
    .AddEnvironmentVariables()
    .Build();

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancellation.Cancel();
};

return await CreditApp.RunAsync(args, AnsiConsole.Console, Environment.GetEnvironmentVariable, configuration, cancellation.Token);
