using AzureClub.P0.Start;
using AzureClub.Shared;

StartArguments options;
try
{
    options = StartArguments.Parse(args, Environment.GetEnvironmentVariable(StartArguments.TokenVariable));
}
catch (ArgumentException e)
{
    Console.Error.WriteLine(e.Message);
    Console.Error.WriteLine(StartArguments.Usage);
    return 2;
}

if (options.Command == StartCommand.Help)
{
    Console.WriteLine(StartArguments.Usage);
    return 0;
}

OpenRouterSettings? openRouter = null;
try
{
    if (options.Command is StartCommand.Run or StartCommand.All && options.OpenRouter)
        openRouter = OpenRouterSettings.Load(options, Directory.GetCurrentDirectory(), Environment.GetEnvironmentVariable);
}
catch (Exception e) when (e is ArgumentException or FormatException or IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine(e.Message);
    return 2;
}

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

// Stan runtime (sesje, logowanie) w profilu użytkownika, osobno od Copilot CLI; ten sam katalog co w pozostałych przykładach.
var dataDirectory = CopilotFactory.DefaultDataDirectory();
Directory.CreateDirectory(dataDirectory);
if (options.Command == StartCommand.Server || options.Runtime != RuntimeKind.SharedServer)
    RuntimeEnvironment.PrepareInProcessRuntime(Console.WriteLine);

try
{
    return options.Command switch
    {
        StartCommand.Server => await StartExample.RunServerAsync(options, dataDirectory, cts.Token),
        StartCommand.All => await ExampleSequence.RunAsync(options, Console.Out,
            (example, ct) => StartExample.RunSessionAsync(example, dataDirectory, Console.Out, ct, example.OpenRouter ? openRouter : null), cts.Token),
        _ => await StartExample.RunSessionAsync(options, dataDirectory, Console.Out, cts.Token, openRouter),
    };
}
catch (OperationCanceledException)
{
    return 130;
}
catch (Exception e) when (StartExample.DescribeFailure(e, options) is { } message)
{
    Console.Error.WriteLine(message);
    return 1;
}
