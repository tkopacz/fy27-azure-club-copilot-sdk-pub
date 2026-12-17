using System.Diagnostics.Metrics;
using AzureClub.Shared;

namespace P2.Ksef;

/// <summary>Metryki przykładu (Meter „AzureClub.Examples”): faktury według ścieżki, czas tury, poprawki, sesje.</summary>
public static class KsefMetrics
{
    public static readonly Counter<long> Invoices = Telemetry.Meter.CreateCounter<long>(
        "ksef.faktury", description: "Przetworzone faktury według ścieżki (regula/agent/kolejka) i wyniku.");

    public static readonly Histogram<double> TurnDuration = Telemetry.Meter.CreateHistogram<double>(
        "ksef.tura.czas", unit: "s", description: "Czas tury agenta wraz z poprawką.");

    public static readonly Counter<long> Corrections = Telemetry.Meter.CreateCounter<long>(
        "ksef.poprawki", description: "Poprawki wysłane do modelu po odrzuceniu przez walidator lub błędzie formatu.");

    public static readonly Counter<long> SessionsCreated = Telemetry.Meter.CreateCounter<long>(
        "ksef.sesje.utworzone", description: "Sesje SDK utworzone dla faktur agenta.");

    public static readonly UpDownCounter<long> SessionsOpen = Telemetry.Meter.CreateUpDownCounter<long>(
        "ksef.sesje.otwarte", description: "Aktualnie otwarte sesje SDK.");

    public static readonly Counter<long> SessionsAborted = Telemetry.Meter.CreateCounter<long>(
        "ksef.sesje.przerwane", description: "Tury przerwane przez AbortAsync (limit czasu).");
}
