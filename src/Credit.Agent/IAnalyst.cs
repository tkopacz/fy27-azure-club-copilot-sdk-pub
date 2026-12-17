using System.Text.Json.Serialization;

namespace AzureClub.Credit.Agent;

/// <summary>Pytanie agenta do analityka (natywne <c>ask_user</c>): treść i opcje do wyboru.</summary>
public sealed record AnalystQuestion([property: JsonPropertyName("pytanie")] string Question, [property: JsonPropertyName("opcje")] IReadOnlyList<string> Options);

/// <summary>Analityk odpowiadający na pytania agenta w trybie <c>Konsola</c> (w P1: <c>SelectionPrompt</c>; w testach: odpowiedź automatyczna).</summary>
public interface IAnalyst
{
    Task<string> AnswerAsync(AnalystQuestion question, CancellationToken ct);
}

/// <summary>Analityk automatyczny: stała odpowiedź albo funkcja (testy, tryb nieinteraktywny); zapisuje zadane pytania.</summary>
public sealed class AutomaticAnalyst(Func<AnalystQuestion, string> answer) : IAnalyst
{
    private readonly List<AnalystQuestion> _questions = [];

    public AutomaticAnalyst(string answer)
        : this(_ => answer)
    {
    }

    public IReadOnlyList<AnalystQuestion> Questions
    {
        get
        {
            lock (_questions) return [.. _questions];
        }
    }

    public Task<string> AnswerAsync(AnalystQuestion question, CancellationToken ct)
    {
        lock (_questions) _questions.Add(question);
        return Task.FromResult(answer(question));
    }
}
