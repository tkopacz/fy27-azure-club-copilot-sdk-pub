using Spectre.Console;

namespace AzureClub.P1.Credit;

/// <summary>Polecenie analityka wpisane po turze agenta.</summary>
internal abstract record Command;

/// <summary>„zgoda W-2026-0412”: rejestruje zgodę klienta na zapytanie BIK (agent nie ma narzędzia do zapisu zgód).</summary>
internal sealed record ConsentCommand(string? ApplicationId) : Command;

internal sealed record ExitCommand : Command;

internal sealed record HelpCommand : Command;

internal sealed record UnknownCommand(string Text) : Command;

internal static class CommandParser
{
    public static Command Parse(string? text)
    {
        var parts = (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return new UnknownCommand("");

        return parts[0].ToLowerInvariant() switch
        {
            "zgoda" when parts.Length == 1 => new ConsentCommand(null),
            "zgoda" when parts.Length == 2 => new ConsentCommand(parts[1]),
            "koniec" or "wyjdz" or "wyjdź" or "exit" or "quit" => new ExitCommand(),
            "pomoc" or "help" or "?" => new HelpCommand(),
            _ => new UnknownCommand(string.Join(' ', parts)),
        };
    }
}

/// <summary>Skąd program bierze kolejne polecenia analityka; <c>null</c> = brak dalszych poleceń (koniec pracy).</summary>
internal interface ICommandSource
{
    string? Next(string prompt);
}

/// <summary>Polecenia wpisywane w konsoli (domyślny, interaktywny tryb).</summary>
internal sealed class ConsoleCommandSource(IAnsiConsole console) : ICommandSource
{
    public string? Next(string prompt) =>
        console.Prompt(new TextPrompt<string>(Markup.Escape(prompt)).AllowEmpty());
}

/// <summary>Skrypt poleceń (<c>--polecenia</c>): po wyczerpaniu zwraca <c>null</c>.</summary>
internal sealed class CommandScript(IEnumerable<string> commands) : ICommandSource
{
    private readonly Queue<string> _queue = new(commands);

    public string? Next(string prompt) => _queue.Count > 0 ? _queue.Dequeue() : null;
}
