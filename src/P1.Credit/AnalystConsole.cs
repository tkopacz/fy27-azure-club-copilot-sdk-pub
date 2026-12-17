using AzureClub.Credit.Agent;
using Spectre.Console;

namespace AzureClub.P1.Credit;

/// <summary>
/// Analityk w konsoli: pytanie agenta (natywne <c>ask_user</c>) jako <see cref="SelectionPrompt{T}"/> z opcjami „uwzględnić 50%” i „nie uwzględniać”.
/// Odpowiedź trafia do audytu (agent) i do argumentu <c>udzial</c> w <c>credit_score</c>.
/// </summary>
internal sealed class AnalystConsole(IAnsiConsole console, object outputLock) : IAnalyst
{
    public Task<string> AnswerAsync(AnalystQuestion question, CancellationToken ct) =>
        Task.Run(() =>
        {
            // blokada wstrzymuje podgląd na żywo, żeby linie agenta nie mieszały się z menu wyboru
            lock (outputLock)
            {
                ct.ThrowIfCancellationRequested();
                console.WriteLine();
                console.Write(new Rule("[yellow]Pytanie agenta do analityka[/]").LeftJustified());

                // token przerywa oczekiwanie na klawisz (Ctrl+C), a nie tylko start zadania
                var answer = question.Options.Count > 0
                    ? new SelectionPrompt<string>()
                        .Title(Markup.Escape(question.Question))
                        .AddChoices(question.Options)
                        .UseConverter(Markup.Escape)
                        .ShowAsync(console, ct).GetAwaiter().GetResult()
                    : new TextPrompt<string>(Markup.Escape(question.Question))
                        .ShowAsync(console, ct).GetAwaiter().GetResult();

                console.MarkupLine($"Odpowiedź analityka: [green]{Markup.Escape(answer)}[/]");
                return answer;
            }
        }, ct);
}

/// <summary>Analityk automatyczny (<c>--auto-analityk</c>): ta sama odpowiedź na każde pytanie, widoczna w konsoli.</summary>
internal sealed class AutoAnalystConsole(IAnsiConsole console, object outputLock, string answer) : IAnalyst
{
    public Task<string> AnswerAsync(AnalystQuestion question, CancellationToken ct)
    {
        lock (outputLock)
        {
            console.MarkupLine($"[yellow]Pytanie agenta:[/] {Markup.Escape(question.Question)}");
            console.MarkupLine($"Odpowiedź analityka (automatyczna): [green]{Markup.Escape(answer)}[/]");
        }

        return Task.FromResult(answer);
    }
}
