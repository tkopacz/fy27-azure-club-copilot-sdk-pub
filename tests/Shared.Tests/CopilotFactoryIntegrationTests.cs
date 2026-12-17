using System.ComponentModel;
using System.Text.Json.Serialization;
using AzureClub.Shared;
using Microsoft.Copilot;

namespace Shared.Tests;

/// <summary>Testy z prawdziwym modelem (konto zalogowane w GitHub CLI): <c>dotnet test --filter Category=Integracja</c>.</summary>
[Trait("Category", "Integracja")]
public class CopilotFactoryIntegrationTests
{
    private sealed record SumResult([property: JsonPropertyName("suma")] int Sum);

    private sealed record LineCountResult([property: JsonPropertyName("liczbaLinii")] int LineCount);

    private static AppOptions Options() => new() { Limits = { LargeOutputBytes = 2000 } };

    [Fact]
    public async Task Session_calls_tool_and_returns_typed_result()
    {
        await using var factory = new CopilotFactory(Options());
        var calls = 0;
        var add = Tools.Define("dodaj", "Dodaje dwie liczby całkowite.",
            ([Description("pierwsza liczba")] int a, [Description("druga liczba")] int b) =>
            {
                Interlocked.Increment(ref calls);
                return new { suma = a + b };
            });

        await using var session = await factory.Client.CreateSessionAsync(factory.SessionOptions([add],
            SystemPrompt.Customize("Asystent testowy. Odpowiada po polsku.", "Obliczenia wyłącznie narzędziami.")));
        using var eventLog = SessionEventLog.Attach(session, Repo.Out("zdarzenia"));

        var turn = await session.TurnAsync<SumResult>(
            "Zadanie: dodać 17 i 25 narzędziem dodaj. Wynik: JSON {\"suma\": liczba}.",
            Json.Options, TimeSpan.FromSeconds(120), _ => []);

        turn.Status.ShouldBe(TurnStatus.Ok, string.Join("; ", turn.Errors));
        turn.Value!.Sum.ShouldBe(42);
        calls.ShouldBeGreaterThan(0);
        eventLog.ToolCalls.ShouldContain(c => c.ToolName == "dodaj" && c.Success);
    }

    [Fact]
    public async Task Exception_in_tool_marks_turn_as_tool_error()
    {
        await using var factory = new CopilotFactory(Options());
        var failing = Tools.Define("pobierz_dane", "Pobiera dane.", () =>
        {
            throw new InvalidOperationException("usługa niedostępna");
#pragma warning disable CS0162
            return "";
#pragma warning restore CS0162
        });

        await using var session = await factory.Client.CreateSessionAsync(factory.SessionOptions([failing],
            SystemPrompt.Customize("Asystent testowy.", "Zawsze wywołaj narzędzie pobierz_dane, nawet gdy zwraca błąd.")));
        using var eventLog = SessionEventLog.Attach(session, Repo.Out("zdarzenia"));

        var turn = await session.TurnAsync<SumResult>(
            "Zadanie: wywołać narzędzie pobierz_dane. Wynik: JSON {\"suma\": 0}.",
            Json.Options, TimeSpan.FromSeconds(120), _ => [], eventLog);

        turn.Status.ShouldBe(TurnStatus.ToolError);
        eventLog.ToolErrors.ShouldNotBeEmpty();
    }

    [Fact]
    public async Task Large_tool_result_is_truncated_to_limit()
    {
        await using var factory = new CopilotFactory(Options());
        var large = Tools.Define("historia", "Zwraca długą historię (wiele linii).",
            () => string.Join('\n', Enumerable.Range(1, 1500).Select(i => $"wiersz {i:0000}: dekretacja 402-01 MPK IT, opis pozycji faktury zakupowej")));

        await using var session = await factory.Client.CreateSessionAsync(factory.SessionOptions([large],
            SystemPrompt.Customize("Asystent testowy.", "Zawsze wywołaj narzędzie historia.")));
        long largestInput = 0;
        using var _ = session.On<SessionEvent>(e =>
        {
            if (e is AssistantUsageEvent u) largestInput = Math.Max(largestInput, u.Data.InputTokens ?? 0);
        });

        var turn = await session.TurnAsync<LineCountResult>(
            "Zadanie: wywołać narzędzie historia i podać liczbę linii, które widzisz. Wynik: JSON {\"liczbaLinii\": liczba}.",
            Json.Options, TimeSpan.FromSeconds(120), _ => []);

        turn.Status.ShouldBe(TurnStatus.Ok, string.Join("; ", turn.Errors));
        // ok. 100 KB surowego wyniku to dziesiątki tysięcy tokenów; z limitem 2 000 B kontekst pozostaje mały
        largestInput.ShouldBeLessThan(15_000);
    }
}
