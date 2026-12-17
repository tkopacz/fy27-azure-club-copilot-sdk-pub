using System.Diagnostics;
using AzureClub.Shared;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace P2.Ksef.Tests;

/// <summary>Kryterium 6: ślad faktury — span <c>faktura</c> (numer, ścieżka, status) z dziećmi dla każdego narzędzia — plus metryki.</summary>
[Collection("Telemetry")]
public class TelemetryTests
{
    [Fact]
    public async Task Agent_invoice_has_span_with_tags_and_children_for_each_tool()
    {
        var spans = new List<Activity>();
        using var provider = Sdk.CreateTracerProviderBuilder().AddSource(Telemetry.SourceName).AddInMemoryExporter(spans).Build();
        var factory = new FakeSessionFactory { CallTools = true };
        var orchestrator = new Orchestrator(TestData.Ksef, factory, TestData.Options());

        await orchestrator.ProcessAsync([TestData.Invoice("FA/2026/11/0147")], CancellationToken.None);
        provider.ForceFlush();

        var invoice = spans.Single(s => s.OperationName == "faktura");
        invoice.GetTagItem("numer").ShouldBe("FA/2026/11/0147");
        invoice.GetTagItem("sciezka").ShouldBe("agent");
        invoice.GetTagItem("status").ShouldBe("zaakceptowana");

        var children = spans.Where(s => s.ParentSpanId == invoice.SpanId).ToList();
        children.ShouldAllBe(s => s.TraceId == invoice.TraceId);
        var tools = children.Where(s => s.OperationName.StartsWith("narzedzie.", StringComparison.Ordinal)).Select(s => s.OperationName).ToList();
        tools.ShouldBe(["narzedzie.plan_kont", "narzedzie.mpk", "narzedzie.dostawca", "narzedzie.historia_dostawcy"], ignoreOrder: true);
        children.ShouldContain(s => s.OperationName == "agent.tura");
        children.Where(s => s.OperationName.StartsWith("narzedzie.", StringComparison.Ordinal))
            .ShouldAllBe(s => s.GetTagItem("faktura") as string == "FA/2026/11/0147");
    }

    [Fact]
    public async Task Rule_invoice_has_span_with_rule_route_and_no_agent_children()
    {
        var spans = new List<Activity>();
        using var provider = Sdk.CreateTracerProviderBuilder().AddSource(Telemetry.SourceName).AddInMemoryExporter(spans).Build();
        var orchestrator = new Orchestrator(TestData.Ksef, new FakeSessionFactory(), TestData.Options());

        await orchestrator.ProcessAsync([TestData.Invoice("FA/2026/11/0140")], CancellationToken.None);
        provider.ForceFlush();

        var invoice = spans.Single(s => s.OperationName == "faktura");
        invoice.GetTagItem("sciezka").ShouldBe("regula");
        invoice.GetTagItem("status").ShouldBe("zaakceptowana");
        spans.ShouldNotContain(s => s.OperationName == "agent.tura");
    }

    [Fact]
    public async Task Turn_status_tag_keeps_polish_values()
    {
        var spans = new List<Activity>();
        using var provider = Sdk.CreateTracerProviderBuilder().AddSource(Telemetry.SourceName).AddInMemoryExporter(spans).Build();
        var factory = new FakeSessionFactory { Answer = (invoice, _, _) => TestData.Posting(invoice, "402-09", "IT", 1m) };
        var orchestrator = new Orchestrator(TestData.Ksef, factory, TestData.Options());

        await orchestrator.ProcessAsync([TestData.Invoice("FA/2026/11/0152")], CancellationToken.None);
        provider.ForceFlush();

        spans.Single(s => s.OperationName == "agent.tura").GetTagItem("status").ShouldBe("BladWalidacji");
    }

    [Fact]
    public async Task Metrics_count_invoices_by_route_turn_duration_and_corrections()
    {
        var measurements = new List<Metric>();
        using var provider = Sdk.CreateMeterProviderBuilder().AddMeter(Telemetry.SourceName).AddInMemoryExporter(measurements).Build();
        var factory = new FakeSessionFactory
        {
            Answer = (invoice, attempt, _) => attempt == 1 && invoice.Number.EndsWith("0152", StringComparison.Ordinal)
                ? TestData.Posting(invoice, "402-09", "IT")
                : FakeSessionFactory.Reasonable(invoice),
        };
        var orchestrator = new Orchestrator(TestData.Ksef, factory, TestData.Options());

        await orchestrator.ProcessAsync(TestData.Ksef.LoadInbox(), CancellationToken.None);
        provider.ForceFlush();

        Sum(measurements, "ksef.faktury", "sciezka", "regula").ShouldBe(27);
        Sum(measurements, "ksef.faktury", "sciezka", "agent").ShouldBe(12);
        Sum(measurements, "ksef.faktury", "sciezka", "kolejka").ShouldBe(1);
        Sum(measurements, "ksef.poprawki").ShouldBeGreaterThanOrEqualTo(1);
        Sum(measurements, "ksef.sesje.utworzone").ShouldBe(12);
        measurements.ShouldContain(m => m.Name == "ksef.tura.czas");
    }

    private static long Sum(IEnumerable<Metric> measurements, string name, string? tag = null, string? value = null)
    {
        long sum = 0;
        foreach (var metric in measurements.Where(m => m.Name == name))
        {
            foreach (var point in metric.GetMetricPoints())
            {
                if (tag is not null && !HasTag(point, tag, value)) continue;
                sum += point.GetSumLong();
            }
        }
        return sum;
    }

    private static bool HasTag(MetricPoint point, string tag, string? value)
    {
        foreach (var t in point.Tags)
        {
            if (t.Key == tag && Equals(t.Value, value)) return true;
        }
        return false;
    }
}
