using System.Collections.Concurrent;
using System.Text;
using System.Text.Json.Serialization;
using Microsoft.Copilot;

namespace AzureClub.Shared;

public sealed record ToolCallRecord(
    [property: JsonPropertyName("idWywolania")] string CallId,
    [property: JsonPropertyName("narzedzie")] string ToolName,
    [property: JsonPropertyName("argumenty")] string? Arguments,
    [property: JsonPropertyName("wynik")] string? Result,
    [property: JsonPropertyName("sukces")] bool Success,
    [property: JsonPropertyName("rozmiarWyniku")] int ResultSize,
    [property: JsonPropertyName("czas")] DateTimeOffset Timestamp);

/// <summary>
/// Subskrypcja zdarzeń sesji: zapis JSONL (<c>out/zdarzenia/{sessionId}.jsonl</c>) i rozpoznanie wywołań narzędzi.
/// Wyjątek w narzędziu nie dociera do modelu z treścią, a <c>SendAndWaitAsync</c> nie zgłasza błędu — dlatego
/// <c>tool.execution_complete</c> z <c>Success = false</c> trafia do <see cref="ToolErrors"/>.
/// </summary>
public sealed class SessionEventLog : IDisposable
{
    private readonly IDisposable _subscription;
    private readonly StreamWriter? _file;
    private readonly object _lock = new();
    private readonly ConcurrentDictionary<string, string> _toolNames = new();
    private readonly ConcurrentDictionary<string, string?> _arguments = new();
    private readonly ConcurrentQueue<ToolCallRecord> _toolCalls = new();
    private readonly ConcurrentQueue<string> _toolErrors = new();
    private long _eventCount;
    private long _lastEventTicks = DateTimeOffset.UtcNow.UtcTicks;

    private SessionEventLog(CopilotSession session, string? filePath)
    {
        SessionId = session.SessionId;
        if (filePath is not null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
            _file = new StreamWriter(new FileStream(filePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite), new UTF8Encoding(false)) { AutoFlush = true };
        }
        _subscription = session.On<SessionEvent>(Handle);
    }

    public string SessionId { get; }

    public IReadOnlyCollection<ToolCallRecord> ToolCalls => _toolCalls;

    public IReadOnlyCollection<string> ToolErrors => _toolErrors;

    public long EventCount => Interlocked.Read(ref _eventCount);

    public DateTimeOffset LastEventAt => new(Interlocked.Read(ref _lastEventTicks), TimeSpan.Zero);

    /// <summary>Zdarzenie zakończenia narzędzia (np. do zliczania rozmiaru wyników w testach LargeOutput).</summary>
    public event Action<ToolCallRecord>? ToolCompleted;

    public event Action<SessionEvent>? EventReceived;

    /// <param name="outputDirectory">Katalog z plikami JSONL; null = bez zapisu na dysk.</param>
    public static SessionEventLog Attach(CopilotSession session, string? outputDirectory = null)
    {
        var file = outputDirectory is null ? null : Path.Combine(outputDirectory, $"{session.SessionId}.jsonl");
        return new SessionEventLog(session, file);
    }

    private void Handle(SessionEvent sessionEvent)
    {
        Interlocked.Increment(ref _eventCount);
        Interlocked.Exchange(ref _lastEventTicks, DateTimeOffset.UtcNow.UtcTicks);

        switch (sessionEvent)
        {
            case ToolExecutionStartEvent start when start.Data.ToolCallId is { } id:
                _toolNames[id] = start.Data.ToolName ?? "?";
                _arguments[id] = start.Data.Arguments?.GetRawText();
                break;
            case ToolExecutionCompleteEvent complete:
                var callId = complete.Data.ToolCallId ?? "";
                _toolNames.TryGetValue(callId, out var name);
                _arguments.TryGetValue(callId, out var arguments);
                var content = complete.Data.Result?.Content;
                var call = new ToolCallRecord(callId, name ?? "?", arguments, content, complete.Data.Success,
                    content is null ? 0 : Encoding.UTF8.GetByteCount(content), complete.Timestamp);
                _toolCalls.Enqueue(call);
                if (!complete.Data.Success)
                    _toolErrors.Enqueue($"{call.ToolName}: {complete.Data.Error?.Message ?? "błąd narzędzia"}");
                ToolCompleted?.Invoke(call);
                break;
        }

        EventReceived?.Invoke(sessionEvent);

        if (_file is null) return;
        string line;
        try { line = sessionEvent.ToJson(); }
        catch (Exception e) { line = $$"""{"type":"{{sessionEvent.Type}}","blad_serializacji":"{{e.GetType().Name}}"}"""; }
        lock (_lock) _file.WriteLine(line.ReplaceLineEndings(" "));
    }

    public void Dispose()
    {
        _subscription.Dispose();
        lock (_lock) _file?.Dispose();
    }
}
