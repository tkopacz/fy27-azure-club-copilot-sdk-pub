using System.Text.Json;
using System.Text.Json.Nodes;
using AzureClub.Shared;
using System.Text.Json.Serialization;

namespace AzureClub.Credit.Agent;

public sealed record ConsentState(bool Bik, [property: JsonPropertyName("dataZgody")] DateTimeOffset? ConsentDate);

/// <summary>
/// Zgody klienta w „systemie wniosków” (<c>zgody.json</c>). Zgodę rejestruje wyłącznie analityk (polecenie konsoli);
/// agent ma do niej dostęp tylko do odczytu (narzędzie <c>rejestr_zgod</c> i hook zgody BIK).
/// </summary>
public sealed class CustomerConsents(string path)
{
    private readonly object _lock = new();

    public string FilePath { get; } = path;

    /// <summary>Kopiuje stan początkowy (<paramref name="pattern"/>) do pliku roboczego i zwraca zgody na tym pliku.</summary>
    public static CustomerConsents WithReset(string pattern, string workingPath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(workingPath))!);
        File.Copy(pattern, workingPath, overwrite: true);
        return new CustomerConsents(workingPath);
    }

    public ConsentState Read(string applicationId)
    {
        lock (_lock)
        {
            var entry = Load()[applicationId]?.AsObject();
            if (entry is null) return new ConsentState(false, null);
            var bik = entry["bik"]?.GetValue<bool>() ?? false;
            var date = entry["dataZgody"]?.GetValue<string>();
            return new ConsentState(bik, date is null ? null : DateTimeOffset.Parse(date, System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    public bool HasBikConsent(string applicationId) => Read(applicationId).Bik;

    public ConsentState RegisterBik(string applicationId, DateTimeOffset? when = null)
    {
        var date = when ?? DateTimeOffset.Now;
        lock (_lock)
        {
            var all = Load();
            all[applicationId] = new JsonObject { ["bik"] = true, ["dataZgody"] = date.ToString("O", System.Globalization.CultureInfo.InvariantCulture) };
            var temporary = FilePath + ".tmp";
            File.WriteAllText(temporary, all.ToJsonString(Json.IndentedOptions));
            File.Move(temporary, FilePath, overwrite: true);
        }
        return new ConsentState(true, date);
    }

    private JsonObject Load() =>
        (File.Exists(FilePath) ? JsonNode.Parse(File.ReadAllText(FilePath))?.AsObject() : null) ?? new JsonObject();
}
