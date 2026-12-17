using System.Diagnostics;
using System.Text.Json;
using Microsoft.Copilot;

namespace AzureClub.Shared;

/// <summary>Minimalna powierzchnia sesji potrzebna turze typowanej (pozwala testować logikę bez modelu).</summary>
public interface ITurnSession
{
    Task<T?> SendAsync<T>(string prompt, JsonSerializerOptions json, TimeSpan timeout, CancellationToken ct);

    Task AbortAsync();
}

public sealed class CopilotTurnSession(CopilotSession session) : ITurnSession
{
    public Task<T?> SendAsync<T>(string prompt, JsonSerializerOptions json, TimeSpan timeout, CancellationToken ct) =>
        session.SendAndWaitAsync<T?>(prompt, json, timeout, ct);

    public Task AbortAsync() => session.AbortAsync();
}

public static class TypedTurn
{
    /// <summary>
    /// Tura z wynikiem typu <typeparamref name="T"/>: po przekroczeniu czasu <c>AbortAsync</c> (sam limit czasu nie przerywa
    /// generowania), po niepoprawnym JSON albo odrzuceniu przez walidator jedna poprawka w tej samej sesji, potem błąd etapu.
    /// Jeżeli dziennik zarejestrował błąd narzędzia, tura dostaje status <see cref="TurnStatus.ToolError"/>.
    /// </summary>
    public static Task<TurnResult<T>> TurnAsync<T>(this CopilotSession session, string prompt, JsonSerializerOptions json,
        TimeSpan timeout, Func<T, IReadOnlyList<string>> validate, SessionEventLog? eventLog = null, CancellationToken ct = default) =>
        new CopilotTurnSession(session).TurnAsync(prompt, json, timeout, validate, eventLog, ct);

    public static async Task<TurnResult<T>> TurnAsync<T>(this ITurnSession session, string prompt, JsonSerializerOptions json,
        TimeSpan timeout, Func<T, IReadOnlyList<string>> validate, SessionEventLog? eventLog = null, CancellationToken ct = default)
    {
        var stopwatch = Stopwatch.StartNew();
        var corrections = 0;
        var toolErrorsBefore = eventLog?.ToolErrors.Count ?? 0;

        TurnResult<T> AppendToolErrors(TurnResult<T> result)
        {
            var newErrors = eventLog?.ToolErrors.Skip(toolErrorsBefore).ToList() ?? [];
            return newErrors.Count == 0 ? result : result.WithToolErrors(newErrors);
        }

        for (var attempt = 0; attempt < 2; attempt++)
        {
            T? result;
            try
            {
                result = await session.SendAsync<T>(prompt, json, timeout, ct);
            }
            catch (Exception e) when (e is TimeoutException || (e is OperationCanceledException && !ct.IsCancellationRequested))
            {
                await session.AbortAsync();
                return AppendToolErrors(TurnResult<T>.TimedOut(stopwatch.Elapsed, corrections));
            }
            catch (Exception e) when (e is JsonException || (e is InvalidOperationException && IsMissingStructuredResponse(e)))
            {
                if (attempt == 0)
                {
                    corrections++;
                    prompt = $"Poprzednia odpowiedź nie była poprawnym JSON zgodnym ze schematem ({e.Message}). Wynik: wyłącznie JSON.";
                    continue;
                }
                return AppendToolErrors(TurnResult<T>.InvalidFormat(e.Message, stopwatch.Elapsed, corrections));
            }
            catch (InvalidOperationException e)
            {
                // błąd sesji (np. model niedostępny), przerwanie albo zamknięta sesja — ponowienie z poprawką formatu nic nie da
                return AppendToolErrors(TurnResult<T>.RuntimeSessionError(e.Message, stopwatch.Elapsed, corrections));
            }

            var errors = result is null ? ["brak wyniku"] : validate(result);
            if (errors.Count == 0)
                return AppendToolErrors(TurnResult<T>.Success(result!, stopwatch.Elapsed, corrections));

            if (attempt == 0)
            {
                corrections++;
                prompt = "Walidator odrzucił wynik:\n- " + string.Join("\n- ", errors) + "\nWynik: poprawiony JSON.";
                continue;
            }
            return AppendToolErrors(TurnResult<T>.RejectedByValidator(result, errors, stopwatch.Elapsed, corrections));
        }

        return AppendToolErrors(TurnResult<T>.InvalidFormat("wyczerpano próby", stopwatch.Elapsed, corrections));
    }

    private static bool IsMissingStructuredResponse(Exception e) =>
        e.GetType() == typeof(InvalidOperationException)
        && e.Message.Contains("without a final structured response", StringComparison.OrdinalIgnoreCase);
}
