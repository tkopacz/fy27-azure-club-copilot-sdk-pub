using System.Diagnostics;
using System.Diagnostics.Metrics;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace AzureClub.Shared;

/// <summary>OpenTelemetry: ślady i metryki aplikacji (OTLP do Aspire Dashboard); kontekst W3C jest przekazywany do runtime Copilot.</summary>
public static class Telemetry
{
    public const string SourceName = "AzureClub.Examples";

    public static ActivitySource Source { get; } = new(SourceName);

    public static Meter Meter { get; } = new(SourceName);

    /// <summary>Uruchamia eksport śladów i metryk; zwrócony obiekt zamyka eksport (flush) przy <c>Dispose</c>.</summary>
    public static IDisposable Start(TelemetryOptions options)
    {
        if (!options.Enabled) return new NoOp();

        var resource = ResourceBuilder.CreateDefault().AddService(options.ServiceName);
        var tracing = Sdk.CreateTracerProviderBuilder()
            .SetResourceBuilder(resource)
            .AddSource(SourceName, "microsoft.copilot")
            .AddOtlpExporter(o => o.Endpoint = new Uri(options.OtlpEndpoint))
            .Build();
        var metrics = Sdk.CreateMeterProviderBuilder()
            .SetResourceBuilder(resource)
            .AddMeter(SourceName)
            .AddOtlpExporter(o => o.Endpoint = new Uri(options.OtlpEndpoint))
            .Build();
        return new CompositeDisposable(tracing, metrics);
    }

    private sealed class NoOp : IDisposable
    {
        public void Dispose() { }
    }

    private sealed class CompositeDisposable(params IDisposable[] items) : IDisposable
    {
        public void Dispose()
        {
            foreach (var item in items) item.Dispose();
        }
    }
}
