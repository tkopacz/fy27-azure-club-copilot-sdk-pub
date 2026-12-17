using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.AI;

namespace AzureClub.Shared;

public sealed record RecordedToolCall(
    [property: JsonPropertyName("narzedzie")] string ToolName,
    [property: JsonPropertyName("argumenty")] string Arguments,
    [property: JsonPropertyName("wynik")] JsonElement? Result,
    [property: JsonPropertyName("czas")] DateTimeOffset Timestamp);

/// <summary>
/// Zapis argumentów i wyników wywołań narzędzi w sesji — dla walidatorów porównujących wynik modelu z wynikiem narzędzia.
/// Narzędzie opakowuje się metodą <see cref="Wrap"/>.
/// </summary>
public sealed class ToolCallRecorder
{
    private readonly ConcurrentQueue<RecordedToolCall> _calls = new();

    public IReadOnlyCollection<RecordedToolCall> Calls => _calls;

    public IEnumerable<RecordedToolCall> ForTool(string name) =>
        _calls.Where(c => c.ToolName == name);

    public AIFunction Wrap(AIFunction tool) => new RecordingFunction(tool, this);

    internal void Record(string tool, AIFunctionArguments arguments, object? result)
    {
        var argumentsJson = JsonSerializer.Serialize(arguments.ToDictionary(p => p.Key, p => p.Value), Json.Options);
        JsonElement? resultJson = result switch
        {
            null => null,
            JsonElement element => element.Clone(),
            _ => JsonSerializer.SerializeToElement(result, Json.Options),
        };
        _calls.Enqueue(new RecordedToolCall(tool, argumentsJson, resultJson, DateTimeOffset.UtcNow));
    }

    private sealed class RecordingFunction(AIFunction inner, ToolCallRecorder recorder) : DelegatingAIFunction(inner)
    {
        protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
        {
            var result = await base.InvokeCoreAsync(arguments, cancellationToken);
            recorder.Record(Name, arguments, result);
            return result;
        }
    }
}
