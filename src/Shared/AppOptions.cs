using Microsoft.Extensions.Configuration;

namespace AzureClub.Shared;

public sealed class ModelOptions
{
    /// <summary>"auto" albo nazwa z katalogu modeli Copilot.</summary>
    [ConfigurationKeyName("Nazwa")]
    public string Name { get; set; } = "auto";

    /// <summary>Katalog danych runtime (stan sesji). Domyślnie katalog w profilu użytkownika, osobny od Copilot CLI.</summary>
    [ConfigurationKeyName("KatalogDanych")]
    public string? DataDirectory { get; set; }
}

public sealed class TelemetryOptions
{
    [ConfigurationKeyName("Wlaczona")]
    public bool Enabled { get; set; } = true;

    /// <summary>OTLP/gRPC aplikacji (Aspire Dashboard: 4317).</summary>
    public string OtlpEndpoint { get; set; } = "http://localhost:4317";

    /// <summary>OTLP/HTTP runtime Copilot (Aspire Dashboard: 4318); puste = telemetria runtime wyłączona.</summary>
    public string? OtlpRuntimeEndpoint { get; set; }

    [ConfigurationKeyName("NazwaUslugi")]
    public string ServiceName { get; set; } = "azureclub";
}

public sealed class LimitOptions
{
    [ConfigurationKeyName("TuraSekundy")]
    public int TurnTimeoutSeconds { get; set; } = 60;

    [ConfigurationKeyName("MaksRownolegle")]
    public int MaxParallelism { get; set; } = 6;

    [ConfigurationKeyName("LargeOutputBajty")]
    public int LargeOutputBytes { get; set; } = 2000;

    /// <summary>Budżet AI Credits na sesję (execution.limits); null = bez limitu.</summary>
    [ConfigurationKeyName("BudzetSesjiAiCredits")]
    public double? SessionAiCreditsBudget { get; set; }
}

public sealed class AppOptions
{
    public const string ModelSection = "Model";
    public const string TelemetrySection = "Telemetria";
    public const string LimitsSection = "Limity";

    public ModelOptions Model { get; set; } = new();

    [ConfigurationKeyName(TelemetrySection)]
    public TelemetryOptions Telemetry { get; set; } = new();

    [ConfigurationKeyName(LimitsSection)]
    public LimitOptions Limits { get; set; } = new();

    public static AppOptions Load(IConfiguration configuration)
    {
        var options = new AppOptions();
        configuration.GetSection(ModelSection).Bind(options.Model);
        configuration.GetSection(TelemetrySection).Bind(options.Telemetry);
        configuration.GetSection(LimitsSection).Bind(options.Limits);
        return options;
    }
}
