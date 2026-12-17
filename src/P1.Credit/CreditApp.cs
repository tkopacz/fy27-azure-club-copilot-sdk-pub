using AzureClub.Credit.Agent;
using AzureClub.Shared;
using Microsoft.Extensions.Configuration;
using Spectre.Console;

namespace AzureClub.P1.Credit;

/// <summary>Przykład 1 „Wniosek kredytowy”: konsola Spectre.Console nad <see cref="CreditAgent"/> w trybie <c>Konsola</c>.</summary>
internal static class CreditApp
{
    public const string DefaultDataDirectory = "dane/kredyt";

    public static async Task<int> RunAsync(
        IReadOnlyList<string> arguments,
        IAnsiConsole console,
        Func<string, string?> environment,
        IConfiguration configuration,
        CancellationToken ct = default)
    {
        RunOptions cli;
        try
        {
            cli = RunOptions.Parse(arguments, environment);
        }
        catch (InvalidArgumentsException error)
        {
            console.MarkupLine($"[red]{Markup.Escape(error.Message)}[/]");
            console.WriteLine(RunOptions.UsageText);
            return ExitCode.InvalidArguments;
        }

        if (cli.Help)
        {
            console.WriteLine(RunOptions.UsageText);
            return ExitCode.Ok;
        }

        var options = AppOptions.Load(configuration);
        var section = configuration.GetSection("Kredyt");
        options.Limits.TurnTimeoutSeconds = cli.TurnSeconds ?? section.GetValue<int?>("TuraSekundy") ?? options.Limits.TurnTimeoutSeconds;
        options.Limits.SessionAiCreditsBudget = section.GetValue<double?>("BudzetSesji") ?? options.Limits.SessionAiCreditsBudget;

        var dataDirectory = ResolveDataDirectory(cli.DataDirectory ?? section["SciezkaDanych"]);
        var interactive = console.Profile.Capabilities.Interactive;
        if (!interactive && cli.AutoAnalyst is null)
        {
            console.MarkupLine("[red]Konsola nie jest interaktywna, a nie podano --auto-analityk: agent nie mógłby zadać pytania analitykowi.[/]");
            console.WriteLine(RunOptions.UsageText);
            return ExitCode.InvalidArguments;
        }

        var applications = AvailableApplications(dataDirectory);
        var applicationId = SelectApplication(cli.ApplicationId, applications, console, dataDirectory);
        if (applicationId is null) return ExitCode.InvalidArguments;

        var outputDirectory = cli.OutputDirectory ?? Repo.Out(applicationId);
        Directory.CreateDirectory(outputDirectory);
        var auditFile = Path.Combine(outputDirectory, "audyt.jsonl");
        File.Delete(auditFile);

        var outputLock = new object();
        IAnalyst analyst = cli.AutoAnalyst is { } answer
            ? new AutoAnalystConsole(console, outputLock, answer)
            : new AnalystConsole(console, outputLock);
        ICommandSource commands = cli.Commands is { } script
            ? new CommandScript(script)
            : interactive ? new ConsoleCommandSource(console) : new CommandScript([]);

        // zgody są kopią roboczą w out/: katalog danych w repozytorium zostaje bez zmian, a każdy przebieg startuje bez zgody
        var services = new CreditServices(dataDirectory, Path.Combine(outputDirectory, "zgody.json"), resetConsents: true);
        using var audit = new Audit(auditFile);
        using var telemetry = Telemetry.Start(options.Telemetry);
        await using var factory = new CopilotFactory(options);
        var agent = new CreditAgent(factory, services, CreditAgent.Mode.Console, audit, analyst);

        ResultPresenter.Header(console, services.Documents.Application(applicationId));
        try
        {
            await using var session = await agent.OpenSessionAsync(applicationId, ct);
            using var preview = new LivePreview(console, outputLock, audit);
            var run = new ConsoleRun(new AgentEvaluationSession(session), services.Consents, audit, console, commands, applicationId, outputDirectory);
            var code = await run.RunAsync(ct);
            console.MarkupLine($"[grey]Audyt: {Markup.Escape(ResultPresenter.DisplayPath(auditFile))} ({audit.Entries.Count} wpisów); wywołań BIK: {services.Bik.CallCount}.[/]");
            return code;
        }
        catch (OperationCanceledException)
        {
            console.MarkupLine("[yellow]Przerwano.[/]");
            audit.Host("przerwano");
            return ExitCode.Cancelled;
        }
    }

    internal static string ResolveDataDirectory(string? path)
    {
        var value = string.IsNullOrWhiteSpace(path) ? DefaultDataDirectory : path;
        return Path.IsPathRooted(value) ? value : Path.Combine(Repo.Root, value);
    }

    internal static IReadOnlyList<string> AvailableApplications(string dataDirectory) =>
        Directory.Exists(dataDirectory)
            ? [.. Directory.EnumerateDirectories(dataDirectory)
                .Where(d => File.Exists(Path.Combine(d, "wniosek.json")))
                .Select(d => Path.GetFileName(d))
                .Order(StringComparer.Ordinal)]
            : [];

    internal static string? SelectApplication(string? requested, IReadOnlyList<string> applications, IAnsiConsole console, string dataDirectory)
    {
        if (applications.Count == 0)
        {
            console.MarkupLine($"[red]Brak wniosków w katalogu {Markup.Escape(dataDirectory)}. Wygeneruj dane: dotnet run --project dane/Generator.[/]");
            return null;
        }

        if (requested is not null)
        {
            var found = applications.FirstOrDefault(a => string.Equals(a, requested, StringComparison.OrdinalIgnoreCase));
            if (found is null)
                console.MarkupLine($"[red]Nie znaleziono wniosku „{Markup.Escape(requested)}”. Dostępne: {Markup.Escape(string.Join(", ", applications))}.[/]");
            return found;
        }

        if (applications.Count == 1) return applications[0];
        if (!console.Profile.Capabilities.Interactive)
        {
            console.MarkupLine($"[red]Wskaż wniosek w argumencie. Dostępne: {Markup.Escape(string.Join(", ", applications))}.[/]");
            return null;
        }

        return console.Prompt(new SelectionPrompt<string>().Title("Wybierz wniosek").AddChoices(applications));
    }
}
