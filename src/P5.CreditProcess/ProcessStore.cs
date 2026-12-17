using System.Text.Json;
using System.Text.Json.Serialization;
using AzureClub.Shared;

namespace AzureClub.P5.CreditProcess;

public sealed record HistoryEntry(
    [property: JsonPropertyName("czas")] DateTimeOffset Time,
    [property: JsonPropertyName("krok")] string Step,
    [property: JsonPropertyName("opis")] string Description,
    [property: JsonPropertyName("pid")] int Pid);

public sealed record SessionEntry(
    [property: JsonPropertyName("czas")] DateTimeOffset Time,
    [property: JsonPropertyName("krok")] string Step,
    [property: JsonPropertyName("pid")] int Pid);

public sealed record ReminderEntry(
    [property: JsonPropertyName("czas")] DateTimeOffset Time,
    [property: JsonPropertyName("port")] string Port,
    [property: JsonPropertyName("idProsby")] string RequestId,
    [property: JsonPropertyName("oczekuje")] TimeSpan Waiting);

/// <summary>
/// Pliki procesu pod <c>out/&lt;wniosek&gt;/</c>: podstawa oceny, historia kroków, decyzje ludzi, licznik sesji Copilot (przeżywa restart procesu),
/// przypomnienia i dokument do akceptacji. Wszystkie pliki mają postać JSON lub JSONL, dopisywane atomowo w obrębie procesu.
/// </summary>
public sealed class ProcessStore(string rootDirectory)
{
    private static readonly object Sync = new();

    public string RootDirectory { get; } = rootDirectory;

    public string DirectoryFor(string applicationId)
    {
        if (string.IsNullOrWhiteSpace(applicationId) || applicationId.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_')))
            throw new ArgumentException($"Niepoprawny identyfikator wniosku: {applicationId}", nameof(applicationId));
        var path = Path.Combine(RootDirectory, applicationId);
        Directory.CreateDirectory(path);
        return path;
    }

    public void History(string applicationId, string step, string description) =>
        Append(applicationId, "historia.jsonl", new HistoryEntry(DateTimeOffset.Now, step, description, Environment.ProcessId));

    public IReadOnlyList<HistoryEntry> ReadHistory(string applicationId) => ReadLines<HistoryEntry>(applicationId, "historia.jsonl");

    public void RecordSession(string applicationId, string step) =>
        Append(applicationId, "sesje.jsonl", new SessionEntry(DateTimeOffset.Now, step, Environment.ProcessId));

    public int SessionCount(string applicationId, string step) => ReadLines<SessionEntry>(applicationId, "sesje.jsonl").Count(w => w.Step == step);

    public Decision SaveDecision(Decision decision)
    {
        var saved = decision with { Time = decision.Time ?? DateTimeOffset.Now };
        Append(decision.ApplicationId, "decyzje.jsonl", saved);
        History(decision.ApplicationId, "Decyzja", $"{DecisionKindNames.Of(saved.Kind)} ({saved.Author}): {saved.Justification}");
        return saved;
    }

    public IReadOnlyList<Decision> ReadDecisions(string applicationId) => ReadLines<Decision>(applicationId, "decyzje.jsonl");

    public void SaveReminder(string applicationId, ReminderEntry entry)
    {
        Append(applicationId, "przypomnienia.jsonl", entry);
        History(applicationId, "Przypomnienie", $"{entry.Port}: oczekuje {entry.Waiting.TotalSeconds:0} s");
    }

    public IReadOnlyList<ReminderEntry> ReadReminders(string applicationId) => ReadLines<ReminderEntry>(applicationId, "przypomnienia.jsonl");

    public void SaveBasis(string applicationId, AssessmentBasis basis) => Save(applicationId, "podstawa-oceny.json", basis);

    public AssessmentBasis ReadBasis(string applicationId) =>
        Load<AssessmentBasis>(applicationId, "podstawa-oceny.json") ?? throw new InvalidOperationException($"Brak podstawy oceny wniosku {applicationId}.");

    public IReadOnlyList<BranchResult> AddBranch(string applicationId, BranchResult branch)
    {
        lock (Sync)
        {
            var collected = Load<List<BranchResult>>(applicationId, "galezie.json") ?? [];
            collected.RemoveAll(g => g.Step == branch.Step);
            collected.Add(branch);
            Save(applicationId, "galezie.json", collected);
            return collected;
        }
    }

    public void ClearBranches(string applicationId)
    {
        lock (Sync)
            File.Delete(Path.Combine(DirectoryFor(applicationId), "galezie.json"));
    }

    public void SaveDocument(string applicationId, Document document) => Save(applicationId, "dokument.json", document);

    public Document ReadDocument(string applicationId) =>
        Load<Document>(applicationId, "dokument.json") ?? throw new InvalidOperationException($"Brak dokumentu do akceptacji wniosku {applicationId}.");

    public void Save<T>(string applicationId, string file, T value) =>
        File.WriteAllText(Path.Combine(DirectoryFor(applicationId), file), JsonSerializer.Serialize(value, Json.IndentedOptions));

    public T? Load<T>(string applicationId, string file)
    {
        var path = Path.Combine(DirectoryFor(applicationId), file);
        return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json.Options) : default;
    }

    private void Append<T>(string applicationId, string file, T value)
    {
        var line = JsonSerializer.Serialize(value, Json.Options) + Environment.NewLine;
        lock (Sync)
            File.AppendAllText(Path.Combine(DirectoryFor(applicationId), file), line);
    }

    private List<T> ReadLines<T>(string applicationId, string file)
    {
        var path = Path.Combine(DirectoryFor(applicationId), file);
        if (!File.Exists(path))
            return [];
        string[] lines;
        lock (Sync)
            lines = File.ReadAllLines(path);
        return lines.Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => JsonSerializer.Deserialize<T>(l, Json.Options)!).ToList();
    }
}
