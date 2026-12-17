using AzureClub.Shared;

namespace P2.Ksef.Tests;

/// <summary>Dane z repozytorium (dane/ksef) wczytywane raz na proces testowy.</summary>
internal static class TestData
{
    private static readonly Lazy<KsefReferenceData> Lazy = new(() => KsefReferenceData.Load(Repo.Data("ksef")));

    public static KsefReferenceData Ksef => Lazy.Value;

    /// <summary>Szablon zadania z pliku promptu, tak jak w aplikacji.</summary>
    public static string TaskTemplate { get; } =
        Prompts.Load("dekretacja-zadanie", Path.Combine(Repo.Root, "src", "P2.Ksef", "prompts"));

    public static OrchestratorOptions Options(int parallelism = 6, TimeSpan? turnTimeout = null, Slowdowns? slowdowns = null) =>
        new() { Parallelism = parallelism, TurnTimeout = turnTimeout ?? TimeSpan.FromSeconds(60), Slowdowns = slowdowns, TaskTemplate = TaskTemplate };

    public static Invoice Invoice(string number) =>
        Ksef.LoadInbox().Single(f => f.Number == number);

    public static Posting Posting(Invoice invoice, string account, string mpk, decimal confidence = 0.95m) =>
        new(invoice.Number,
            [.. invoice.Lines.Select(w => new PostingLine(w.Number, account, mpk, "test", w.NetValue, "uzasadnienie", ["opis"]))],
            confidence, []);

    /// <summary>Dekretacja zgodna z polityką dla faktury 0147: 010-04, 402-03, 402-05, MPK IT.</summary>
    public static Posting Valid0147(Invoice invoice, decimal confidence = 0.95m) =>
        new(invoice.Number,
            [.. invoice.Lines.Select(w => new PostingLine(
                w.Number, w.Number switch { 1 => "010-04", 2 => "402-03", _ => "402-05" }, "IT", "test", w.NetValue, "uzasadnienie", ["opis"]))],
            confidence, []);
}
