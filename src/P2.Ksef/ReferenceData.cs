using System.Globalization;

namespace P2.Ksef;

public sealed record Account(string Number, string Name, bool Active, bool MpkRequired, string? Successor);

public sealed record Mpk(string Code, string Name, bool Active);

public sealed record SupplierRule(string Account, string Mpk, string Category, IReadOnlyList<string> Keywords);

public sealed record Supplier(string Nip, string Name, bool Known, SupplierRule? Rule);

public sealed record HistoryEntry(string Nip, DateOnly Date, string Description, string Account, string Mpk);

public sealed class ChartOfAccounts(IReadOnlyList<Account> accounts)
{
    public IReadOnlyList<Account> Accounts { get; } = accounts;

    public Account? Find(string number) =>
        Accounts.FirstOrDefault(k => string.Equals(k.Number, number?.Trim(), StringComparison.Ordinal));

    public IReadOnlyList<Account> Search(string? phrase, int max = 10) =>
        Phrase.Search(Accounts, phrase, k => k.Number, k => k.Number + " " + k.Name, max);
}

public sealed class MpkList(IReadOnlyList<Mpk> items)
{
    public IReadOnlyList<Mpk> Items { get; } = items;

    public Mpk? Find(string code) =>
        Items.FirstOrDefault(m => string.Equals(m.Code, code?.Trim(), StringComparison.Ordinal));

    public IReadOnlyList<Mpk> Search(string? phrase, int max = 10) =>
        Phrase.Search(Items, phrase, m => m.Code, m => m.Code + " " + m.Name, max);
}

public sealed class Suppliers(IReadOnlyList<Supplier> all)
{
    public IReadOnlyList<Supplier> All { get; } = all;

    public Supplier? Find(string nip)
    {
        var normalized = Nip.Normalize(nip);
        return All.FirstOrDefault(d => d.Nip == normalized);
    }
}

/// <summary>Historia dekretacji dostawców: od najnowszej do najstarszej.</summary>
public sealed class PostingHistory(IReadOnlyList<HistoryEntry> entries)
{
    private readonly ILookup<string, HistoryEntry> _byNip =
        entries.OrderByDescending(w => w.Date).ToLookup(w => w.Nip, StringComparer.Ordinal);

    public IReadOnlyList<HistoryEntry> For(string nip, string? phrase = null)
    {
        var supplierEntries = _byNip[Nip.Normalize(nip)];
        if (string.IsNullOrWhiteSpace(phrase)) return [.. supplierEntries];
        return [.. supplierEntries.Where(w => Phrase.MatchesAll(w.Description + " " + w.Account + " " + w.Mpk, phrase))];
    }
}

public static class Nip
{
    /// <summary>Same cyfry: bez prefiksu kraju, spacji i myślników.</summary>
    public static string Normalize(string? nip)
    {
        var digits = new string((nip ?? "").Where(char.IsAsciiDigit).ToArray());
        return digits;
    }
}

/// <summary>Dane księgowe przykładu: plan kont, MPK, dostawcy z regułami, historia dekretacji i skrzynka faktur.</summary>
public sealed class KsefReferenceData(string directoryPath, ChartOfAccounts chartOfAccounts, MpkList mpk, Suppliers suppliers, PostingHistory history)
{
    public string DirectoryPath { get; } = directoryPath;

    public ChartOfAccounts ChartOfAccounts { get; } = chartOfAccounts;

    public MpkList Mpk { get; } = mpk;

    public Suppliers Suppliers { get; } = suppliers;

    public PostingHistory History { get; } = history;

    public static KsefReferenceData Load(string directoryPath)
    {
        var chartOfAccounts = new ChartOfAccounts([.. Csv.Load(Path.Combine(directoryPath, "plan-kont.csv")).Select(w => new Account(
            w["konto"], w["nazwa"], IsYes(w["aktywne"]), IsYes(w["mpk_wymagane"]), NullIfEmpty(w["nastepca"])))]);

        var mpk = new MpkList([.. Csv.Load(Path.Combine(directoryPath, "mpk.csv")).Select(w => new Mpk(
            w["kod"], w["nazwa"], IsYes(w["aktywne"])))]);

        var suppliers = new Suppliers([.. Csv.Load(Path.Combine(directoryPath, "dostawcy.csv")).Select(w => new Supplier(
            Nip.Normalize(w["nip"]), w["nazwa"], IsYes(w["znany"]),
            string.IsNullOrWhiteSpace(w["regula_konto"])
                ? null
                : new SupplierRule(w["regula_konto"], w["regula_mpk"], w["regula_kategoria"],
                    [.. w["regula_slowa"].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)])))]);

        var history = new PostingHistory([.. Csv.Load(Path.Combine(directoryPath, "historia-dekretacji.csv")).Select(w => new HistoryEntry(
            Nip.Normalize(w["nip"]), DateOnly.ParseExact(w["data"], "yyyy-MM-dd", CultureInfo.InvariantCulture), w["opis"], w["konto"], w["mpk"]))]);

        return new KsefReferenceData(directoryPath, chartOfAccounts, mpk, suppliers, history);
    }

    /// <summary>Faktury ze skrzynki <c>inbox/*.xml</c> w kolejności numerów.</summary>
    public IReadOnlyList<Invoice> LoadInbox(string? inboxDirectory = null) =>
        [.. Directory.EnumerateFiles(inboxDirectory ?? Path.Combine(DirectoryPath, "inbox"), "*.xml")
            .Order(StringComparer.Ordinal)
            .Select(Fa3Reader.Load)
            .OrderBy(f => f.Number, StringComparer.Ordinal)];

    private static bool IsYes(string value) => string.Equals(value.Trim(), "tak", StringComparison.OrdinalIgnoreCase);

    private static string? NullIfEmpty(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
