using System.Text.Json.Serialization;

namespace AzureClub.Shared;

public enum TurnStatus
{
    Ok,
    Timeout,
    [JsonStringEnumMemberName("bladFormatu")] FormatError,
    [JsonStringEnumMemberName("bladNarzedzia")] ToolError,
    [JsonStringEnumMemberName("bladWalidacji")] ValidationError,
    [JsonStringEnumMemberName("bladSesji")] SessionError,
}

public static class TurnStatusNames
{
    /// <summary>Dotychczasowa (polska) nazwa statusu tury w konsoli, audycie, komunikatach błędów i tagach telemetrii.</summary>
    public static string DisplayName(this TurnStatus status) => status switch
    {
        TurnStatus.FormatError => "BladFormatu",
        TurnStatus.ToolError => "BladNarzedzia",
        TurnStatus.ValidationError => "BladWalidacji",
        TurnStatus.SessionError => "BladSesji",
        _ => status.ToString(),
    };
}

/// <summary>Wynik tury z wynikiem typu <typeparamref name="T"/> i czasem trwania.</summary>
public sealed record TurnResult<T>(
    [property: JsonPropertyName("status")] TurnStatus Status,
    [property: JsonPropertyName("wynik")] T? Value,
    [property: JsonPropertyName("bledy")] IReadOnlyList<string> Errors,
    [property: JsonPropertyName("czas")] TimeSpan Duration,
    [property: JsonPropertyName("poprawki")] int Corrections)
{
    public bool Ok => Status == TurnStatus.Ok;

    public static TurnResult<T> Success(T value, TimeSpan duration, int corrections) => new(TurnStatus.Ok, value, [], duration, corrections);

    public static TurnResult<T> TimedOut(TimeSpan duration, int corrections) =>
        new(TurnStatus.Timeout, default, ["przekroczony czas"], duration, corrections);

    public static TurnResult<T> InvalidFormat(string error, TimeSpan duration, int corrections) =>
        new(TurnStatus.FormatError, default, [error], duration, corrections);

    public static TurnResult<T> RejectedByValidator(T? value, IReadOnlyList<string> errors, TimeSpan duration, int corrections) =>
        new(TurnStatus.ValidationError, value, errors, duration, corrections);

    public static TurnResult<T> RuntimeSessionError(string error, TimeSpan duration, int corrections) =>
        new(TurnStatus.SessionError, default, [error], duration, corrections);

    public TurnResult<T> WithToolErrors(IReadOnlyList<string> errors) =>
        this with { Status = TurnStatus.ToolError, Errors = [.. errors, .. Errors] };
}
