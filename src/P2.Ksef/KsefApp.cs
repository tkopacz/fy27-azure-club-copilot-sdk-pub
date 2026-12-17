using System.Diagnostics;
using System.Text;
using AzureClub.Shared;
using Microsoft.Extensions.Configuration;
using Spectre.Console;

namespace P2.Ksef;

public static class KsefApp
{
    public static async Task<int> RunAsync(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        KsefArguments arguments;
        try
        {
            arguments = KsefArguments.Parse(args);
        }
        catch (ArgumentException e)
        {
            Console.Error.WriteLine(e.Message);
            Console.Error.WriteLine(KsefArguments.Usage);
            return 2;
        }

        if (arguments.Help)
        {
            Console.WriteLine(KsefArguments.Usage);
            return 0;
        }

        var configuration = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: true)
            .AddEnvironmentVariables("AZURECLUB_")
            .Build();
        var options = AppOptions.Load(configuration);

        var dataDirectory = DictionaryDirectory(arguments);
        var data = KsefReferenceData.Load(dataDirectory);
        var invoices = data.LoadInbox(arguments.Inbox)
            .Where(f => arguments.Only.Count == 0 || arguments.Only.Contains(f.Number))
            .ToList();
        if (invoices.Count == 0)
        {
            Console.Error.WriteLine("Skrzynka jest pusta (brak faktur FA(3) do przetworzenia).");
            return 1;
        }

        var output = arguments.Output ?? Repo.Out();
        var orchestratorOptions = new OrchestratorOptions
        {
            Parallelism = arguments.Parallelism ?? options.Limits.MaxParallelism,
            TurnTimeout = arguments.TurnTimeout ?? TimeSpan.FromSeconds(options.Limits.TurnTimeoutSeconds),
            Slowdowns = arguments.Slowdowns.Count > 0 ? Slowdowns.Parse([.. arguments.Slowdowns]) : null,
            TaskTemplate = Prompts.Load("dekretacja-zadanie"),
        };

        using var cancellation = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cancellation.Cancel();
        };

        Console.WriteLine($"Faktury: {invoices.Count}, równolegle: {orchestratorOptions.Parallelism}, limit tury: {orchestratorOptions.TurnTimeout.TotalSeconds:0.#} s, model: {options.Model.Name}");

        using var telemetry = Telemetry.Start(options.Telemetry);
        await using var copilot = new CopilotFactory(options);
        var system = SystemPrompt.Customize(Prompts.Load("dekretacja-system"), Prompts.Load("dekretacja-zasady"));
        var factory = new CopilotSessionFactory(copilot, system, Path.Combine(output, "zdarzenia"));
        var orchestrator = new Orchestrator(data, factory, orchestratorOptions);

        var stopwatch = Stopwatch.StartNew();
        IReadOnlyList<KsefInvoiceResult> results;
        try
        {
            results = await ProgressView.Select(arguments.Logs).RunAsync(orchestrator, invoices, cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine($"Przerwano. Sesje otwarte: {orchestrator.Sessions.Open}.");
            return 130;
        }
        stopwatch.Stop();

        var summary = RunSummary.From(results, orchestrator.Sessions, stopwatch.Elapsed);
        await KsefResults.SaveAsync(output, results, summary);
        Print(summary, output);
        return summary.SessionsOpen == 0 ? 0 : 1;
    }

    /// <summary>Słowniki: <c>--dane</c>, w drugiej kolejności katalog nadrzędny skrzynki (gdy zawiera dostawcy.csv), na końcu dane/ksef w repozytorium.</summary>
    private static string DictionaryDirectory(KsefArguments arguments)
    {
        if (arguments.Data is not null) return arguments.Data;
        if (arguments.Inbox is not null && Directory.GetParent(Path.GetFullPath(arguments.Inbox))?.FullName is { } parent
            && File.Exists(Path.Combine(parent, "dostawcy.csv")))
            return parent;
        return Repo.Data("ksef");
    }

    private static void Print(RunSummary summary, string output)
    {
        var table = new Table().RoundedBorder().Title("Podsumowanie przebiegu").AddColumn("Miara").AddColumn("Wartość");
        foreach (var (name, value) in summary.Rows())
            table.AddRow(Markup.Escape(name), Markup.Escape(value));
        AnsiConsole.Write(table);
        Console.WriteLine($"Wyniki: {Path.Combine(output, "dekretacje.jsonl")}, {Path.Combine(output, "raport.md")}");
    }
}
