using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AzureClub.Shared;
using System.Text.Json.Serialization;

namespace AzureClub.Credit.Agent;

public static class AuditEntryKind
{
    /// <summary>Decyzja hooka <c>OnPreToolUse</c> dla każdego wywołania narzędzia (allow / deny).</summary>
    public const string Hook = "hook";
    /// <summary>Zakończone wywołanie narzędzia (<c>OnPostToolUse</c>): czas, persona, SHA-256 argumentów, rozmiar wyniku.</summary>
    public const string Tool = "narzedzie";
    /// <summary>Zakończenie pracy persony (<c>OnSubagentStop</c>).</summary>
    public const string Persona = "persona";
    /// <summary>Pytanie do analityka i jego odpowiedź.</summary>
    public const string Analyst = "analityk";
    /// <summary>Zdarzenia hosta: zgoda klienta, początek i koniec tury, wynik walidatora.</summary>
    public const string Host = "host";
}

public sealed record AuditEntry(
    [property: JsonPropertyName("czas")] DateTimeOffset Time,
    [property: JsonPropertyName("rodzaj")] string Kind,
    string? Persona = null,
    [property: JsonPropertyName("narzedzie")] string? Tool = null,
    [property: JsonPropertyName("idWywolania")] string? CallId = null,
    [property: JsonPropertyName("decyzja")] string? Decision = null,
    [property: JsonPropertyName("powod")] string? Reason = null,
    [property: JsonPropertyName("argumentySha256")] string? ArgumentsSha256 = null,
    [property: JsonPropertyName("rozmiarWyniku")] int? ResultSize = null,
    [property: JsonPropertyName("sukces")] bool? Success = null,
    [property: JsonPropertyName("tresc")] string? Content = null);

/// <summary>
/// Dziennik audytu (JSONL): wszystkie wywołania narzędzi, decyzje hooków, persony i odpowiedzi analityka.
/// Argumenty narzędzi zapisywane wyłącznie jako SHA-256 (bez treści), by dziennik nie powielał danych wniosku.
/// </summary>
public sealed class Audit : IDisposable
{
    private readonly ConcurrentQueue<AuditEntry> _entries = new();
    private readonly StreamWriter? _file;
    private readonly object _lock = new();

    /// <param name="path">Plik JSONL (dopisywanie); null = wyłącznie pamięć (testy).</param>
    public Audit(string? path = null)
    {
        if (path is null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        _file = new StreamWriter(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite), new UTF8Encoding(false)) { AutoFlush = true };
    }

    public IReadOnlyCollection<AuditEntry> Entries => _entries;

    /// <summary>Podgląd na żywo (konsola): wywoływane w wątku zapisującego wpis; błąd odbiorcy nie przerywa audytu.</summary>
    public event Action<AuditEntry>? Written;

    public static string Sha256(string? text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text ?? ""))).ToLowerInvariant();

    public void Hook(string? persona, string tool, string? callId, string? arguments, string decision, string? reason = null) =>
        Write(new AuditEntry(DateTimeOffset.UtcNow, AuditEntryKind.Hook, persona, tool, callId, decision, reason, Sha256(arguments)));

    public void Tool(string? persona, string tool, string? callId, string? arguments, string? result, bool success) =>
        Write(new AuditEntry(DateTimeOffset.UtcNow, AuditEntryKind.Tool, persona, tool, callId,
            ArgumentsSha256: Sha256(arguments), ResultSize: result is null ? 0 : Encoding.UTF8.GetByteCount(result), Success: success));

    public void Persona(string persona, string? endReason, int responseLength) =>
        Write(new AuditEntry(DateTimeOffset.UtcNow, AuditEntryKind.Persona, persona, Reason: endReason, ResultSize: responseLength));

    public void AnalystAnswer(string question, string answer) =>
        Write(new AuditEntry(DateTimeOffset.UtcNow, AuditEntryKind.Analyst, Decision: answer, Content: question));

    public void Host(string eventName, string? details = null) =>
        Write(new AuditEntry(DateTimeOffset.UtcNow, AuditEntryKind.Host, Decision: eventName, Content: details));

    private void Write(AuditEntry entry)
    {
        _entries.Enqueue(entry);
        if (_file is not null)
        {
            var line = JsonSerializer.Serialize(entry, Json.Options);
            lock (_lock) _file.WriteLine(line);
        }

        try
        {
            Written?.Invoke(entry);
        }
        catch (Exception)
        {
            // podgląd nie może przerwać wywołania narzędzia ani zgubić wpisu audytu
        }
    }

    public void Dispose()
    {
        lock (_lock) _file?.Dispose();
    }
}
