using System.Text.Json;
using AzureClub.Shared;
using System.Text.Json.Serialization;

namespace AzureClub.Credit.Agent;

/// <summary>Pozycja raportu BIK: rata (<see cref="Installment"/>) albo limit karty (<see cref="Limit"/>).</summary>
public sealed record BikEntry([property: JsonPropertyName("instytucja")] string Institution, [property: JsonPropertyName("rodzaj")] string Kind, [property: JsonPropertyName("rata")] decimal? Installment, decimal? Limit);

/// <summary>Usługa BIK testowa (dane z <c>bik.json</c>) z licznikiem wywołań — kryterium: bez zgody licznik pozostaje 0.</summary>
public sealed class BikService
{
    private readonly Dictionary<string, List<BikEntry>> _reports;
    private int _callCount;

    public BikService(string bikPath)
    {
        _reports = JsonSerializer.Deserialize<Dictionary<string, List<BikEntry>>>(File.ReadAllText(bikPath), Json.Options)
            ?? [];
    }

    public int CallCount => Volatile.Read(ref _callCount);

    public IReadOnlyList<BikEntry> Report(string applicationId)
    {
        Interlocked.Increment(ref _callCount);
        return _reports.TryGetValue(applicationId, out var entries) ? entries : [];
    }
}
