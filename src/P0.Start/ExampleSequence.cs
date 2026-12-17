using Microsoft.Copilot;

namespace AzureClub.P0.Start;

/// <summary>Uruchamia lokalne przykłady kolejno, bez zewnętrznego serwera.</summary>
public static class ExampleSequence
{
    public static async Task<int> RunAsync(StartArguments args, TextWriter output,
        Func<StartArguments, CancellationToken, Task<int>> runExample, CancellationToken ct)
    {
        var github = args with { OpenRouter = false, Model = args.OpenRouter ? "auto" : args.Model };
        var examples = new List<(string Name, StartArguments Options)>
        {
            ("Wspólny runtime: dwie sesje i wznowienie", github with
            {
                Command = StartCommand.Run, Mode = CopilotClientMode.Empty, Runtime = RuntimeKind.InProcess,
                Demo = true, SeparateRuntimesDemo = false, Prompt = StartArguments.DefaultPrompt(CopilotClientMode.Empty),
            }),
            ("Osobny runtime dla każdej sesji i wznowienie", github with
            {
                Command = StartCommand.Run, Mode = CopilotClientMode.Empty, Runtime = RuntimeKind.ChildProcess,
                Demo = false, SeparateRuntimesDemo = true, Prompt = StartArguments.DefaultPrompt(CopilotClientMode.Empty),
            }),
            ("Empty: runtime w procesie i własne narzędzie", github with
            {
                Command = StartCommand.Run, Mode = CopilotClientMode.Empty, Runtime = RuntimeKind.InProcess,
                Demo = false, SeparateRuntimesDemo = false, Prompt = StartArguments.DefaultPrompt(CopilotClientMode.Empty),
            }),
            ("CodingAgent: runtime w procesie i narzędzia wbudowane", github with
            {
                Command = StartCommand.Run, Mode = CopilotClientMode.CodingAgent, Runtime = RuntimeKind.InProcess,
                Demo = false, SeparateRuntimesDemo = false, Prompt = StartArguments.DefaultPrompt(CopilotClientMode.CodingAgent),
            }),
        };
        if (args.OpenRouter)
            examples.Add(("OpenRouter: własny model i klucz BYOK", args with
            {
                Command = StartCommand.Run, Mode = CopilotClientMode.Empty, Runtime = RuntimeKind.InProcess,
                Demo = false, SeparateRuntimesDemo = false, Prompt = StartArguments.DefaultPrompt(CopilotClientMode.Empty),
            }));

        for (var i = 0; i < examples.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var (name, options) = examples[i];
            output.WriteLine($"\n=== Przykład {i + 1}/{examples.Count}: {name} ===");
            var result = await runExample(options, ct);
            if (result != 0)
            {
                output.WriteLine($"Przykład {i + 1} zakończył się błędem (kod {result}); przerywam pokaz.");
                return result;
            }
        }
        if (!args.OpenRouter)
            output.WriteLine("\nOpenRouter pominięto: aby uruchomić przykład BYOK, skonfiguruj klucz i model oraz podaj --openrouter.");
        output.WriteLine("\nZakończono wybrane przykłady.");
        return 0;
    }
}
