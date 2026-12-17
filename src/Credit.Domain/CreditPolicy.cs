using System.Text.Json;
using System.Text.Json.Serialization;

namespace AzureClub.Credit.Domain;

/// <summary>Parametry polityki kredytowej banku przykładowego (<c>dane/kredyt/polityka.json</c>); wartości procentowe jako punkty procentowe (40 = 40%), udziały jako ułamki (0,7 = 70%).</summary>
public sealed record CreditPolicy
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
        ReadCommentHandling = JsonCommentHandling.Skip,
    };

    public static CreditPolicy Default { get; } = new();

    /// <summary>Limit DTI w punktach procentowych.</summary>
    [JsonPropertyName("limitDtiProc")]
    public decimal DtiLimitPercent { get; init; } = 40m;

    /// <summary>Limit LTV w punktach procentowych (przykład 5).</summary>
    [JsonPropertyName("limitLtvProc")]
    public decimal LtvLimitPercent { get; init; } = 80m;

    /// <summary>Kwota, do której decyzję podejmuje analityk; powyżej — komitet (przykład 5).</summary>
    [JsonPropertyName("limitDecyzyjnyAnalityka")]
    public decimal AnalystDecisionLimit { get; init; } = 300_000m;

    /// <summary>Jaka część średniego miesięcznego przychodu z działalności liczy się do dochodu.</summary>
    [JsonPropertyName("udzialDochoduDzialalnosci")]
    public decimal BusinessIncomeShare { get; init; } = 0.70m;

    /// <summary>Udział (dodatkowy) dochodu z działalności krótszej niż <see cref="MinBusinessMonths"/> — wyłącznie za zgodą analityka, w przeciwnym razie 0.</summary>
    [JsonPropertyName("udzialDzialalnosciKrotszejNizMinimum")]
    public decimal ShortBusinessIncomeShare { get; init; } = 0.50m;

    [JsonPropertyName("minMiesiecyDzialalnosci")]
    public int MinBusinessMonths { get; init; } = 12;

    /// <summary>Miesięczne obciążenie z karty kredytowej jako ułamek limitu, niezależnie od zadłużenia.</summary>
    [JsonPropertyName("procentLimituKarty")]
    public decimal CardLimitPercent { get; init; } = 0.03m;

    public static CreditPolicy FromJson(string json) =>
        JsonSerializer.Deserialize<CreditPolicy>(json, JsonOptions) ?? Default;

    public static CreditPolicy Load(string path) => FromJson(File.ReadAllText(path));
}
