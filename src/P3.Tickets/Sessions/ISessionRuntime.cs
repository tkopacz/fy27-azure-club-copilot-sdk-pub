using System.Text.Json.Serialization;

namespace AzureClub.Tickets.Sessions;

public sealed record SessionContext(string SessionId, string Tenant, string UserId);

public sealed record HistoryMessage([property: JsonPropertyName("rola")] string Role, [property: JsonPropertyName("tekst")] string Text);

/// <summary>
/// Granica między warstwą HTTP a runtime Copilota. Endpointy wołają ją dopiero po sprawdzeniu właściciela,
/// dlatego test z licznikiem wywołań dowodzi, że żądanie nie-właściciela nie dotyka runtime.
/// </summary>
public interface ISessionRuntime
{
    Task CreateAsync(SessionContext ctx, CancellationToken ct);

    /// <summary>Wznawia sesję po padzie instancji (lub pobiera ją z pamięci) i zwraca historię wiadomości z dziennika sesji.</summary>
    Task<IReadOnlyList<HistoryMessage>> OpenAsync(SessionContext ctx, CancellationToken ct);

    /// <summary>Wysyła wiadomość klienta; <paramref name="wait"/> = false zwraca od razu (odpowiedź płynie strumieniem zdarzeń).</summary>
    Task<string?> SendAsync(SessionContext ctx, string text, bool wait, CancellationToken ct);

    Task DeleteAsync(SessionContext ctx, CancellationToken ct);
}
