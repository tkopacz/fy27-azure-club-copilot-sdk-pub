using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using AzureClub.Shared;
using Microsoft.Extensions.AI;

namespace P2.Ksef;

/// <summary>Diagnostyczne opóźnienia narzędzi (<c>--spowolnij historia_dostawcy=90s</c>): pokaz limitu czasu tury i AbortAsync.</summary>
public sealed partial class Slowdowns
{
    public static readonly IReadOnlyList<string> ToolNames = ["plan_kont", "mpk", "dostawca", "historia_dostawcy"];

    private readonly Dictionary<string, TimeSpan> _delays = new(StringComparer.Ordinal);

    public static Slowdowns Parse(params string[] entries)
    {
        var result = new Slowdowns();
        foreach (var entry in entries)
        {
            var parts = entry.Split('=', 2);
            if (parts.Length != 2) throw new ArgumentException($"Spowolnienie „{entry}”: oczekiwano nazwa=czas, np. historia_dostawcy=90s.");
            if (!ToolNames.Contains(parts[0]))
                throw new ArgumentException($"Spowolnienie „{entry}”: nieznane narzędzie (dozwolone: {string.Join(", ", ToolNames)}).");

            var match = DurationRegex().Match(parts[1].Trim());
            if (!match.Success) throw new ArgumentException($"Spowolnienie „{entry}”: nieprawidłowy czas (np. 90s, 2m, 1500ms).");

            var value = double.Parse(match.Groups[1].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
            result._delays[parts[0]] = match.Groups[2].Value switch
            {
                "ms" => TimeSpan.FromMilliseconds(value),
                "m" => TimeSpan.FromMinutes(value),
                _ => TimeSpan.FromSeconds(value),
            };
        }
        return result;
    }

    public TimeSpan? For(string tool) => _delays.TryGetValue(tool, out var delay) ? delay : null;

    public bool IsEmpty => _delays.Count == 0;

    [GeneratedRegex(@"^(\d+(?:[.,]\d+)?)(ms|s|m)?$")]
    private static partial Regex DurationRegex();
}

/// <summary>
/// Narzędzia agenta dla jednej faktury: zakres (NIP sprzedawcy) siedzi w domknięciu, a nie w parametrach modelu.
/// Każde wywołanie tworzy span potomny spanu faktury (kontekst Activity nie przepływa do handlerów narzędzi SDK, więc rodzic jest jawny).
/// </summary>
public sealed class KsefTools
{
    private readonly KsefReferenceData _data;
    private readonly Invoice _invoice;
    private readonly ActivityContext _parent;
    private readonly Slowdowns? _slowdowns;
    private readonly CancellationToken _cancellation;

    public KsefTools(KsefReferenceData data, Invoice invoice, ActivityContext parent, Slowdowns? slowdowns, CancellationToken cancellation)
    {
        _data = data;
        _invoice = invoice;
        _parent = parent;
        _slowdowns = slowdowns;
        _cancellation = cancellation;

        Functions =
        [
            Tools.Define("plan_kont", "Wyszukuje konta w planie kont po frazie (numer lub nazwa); zwraca do 10 kont z flagą aktywne i następcą konta wycofanego.", ChartOfAccountsAsync),
            Tools.Define("mpk", "Wyszukuje miejsca powstawania kosztów (MPK) po frazie; zwraca do 10 kodów z flagą aktywne.", MpkAsync),
            Tools.Define("dostawca", "Zwraca dane dostawcy z bieżącej faktury: nazwę, czy jest znany i jego regułę domyślną.", SupplierAsync),
            Tools.Define("historia_dostawcy", "Zwraca dotychczasowe dekretacje dostawcy z bieżącej faktury (od najnowszej); opcjonalna fraza zawęża wynik.", HistoryAsync),
        ];
    }

    public IReadOnlyList<AIFunction> Functions { get; }

    private sealed record AccountDto(
        [property: JsonPropertyName("konto")] string Account,
        [property: JsonPropertyName("nazwa")] string Name,
        [property: JsonPropertyName("aktywne")] bool Active,
        [property: JsonPropertyName("mpkWymagane")] bool MpkRequired,
        [property: JsonPropertyName("nastepca")] string? Successor);

    private sealed record MpkDto(
        [property: JsonPropertyName("kod")] string Code,
        [property: JsonPropertyName("nazwa")] string Name,
        [property: JsonPropertyName("aktywne")] bool Active);

    private sealed record RuleDto(
        [property: JsonPropertyName("konto")] string Account,
        string Mpk,
        [property: JsonPropertyName("kategoria")] string Category);

    private sealed record SupplierDto(
        string Nip,
        [property: JsonPropertyName("nazwa")] string Name,
        [property: JsonPropertyName("znany")] bool Known,
        [property: JsonPropertyName("regulaDomyslna")] RuleDto? DefaultRule);

    private sealed record HistoryEntryDto(
        [property: JsonPropertyName("data")] string Date,
        [property: JsonPropertyName("opis")] string Description,
        [property: JsonPropertyName("konto")] string Account,
        string Mpk);

    private sealed record ToolErrorDto([property: JsonPropertyName("blad")] string Error);

    // Nazwy parametrów (fraza, nip) wyznaczają schemat narzędzia widziany przez model — zostają po polsku.
    private Task<string> ChartOfAccountsAsync([Description("Fraza: numer konta lub słowa z nazwy, np. licencje albo 402-03.")] string fraza, CancellationToken ct = default) =>
        ExecuteAsync("plan_kont", ct, () => Tools.ResultJson(_data.ChartOfAccounts.Search(fraza)
            .Select(k => new AccountDto(k.Number, k.Name, k.Active, k.MpkRequired, k.Successor))));

    private Task<string> MpkAsync([Description("Fraza: kod MPK lub słowa z nazwy, np. IT albo logistyka.")] string fraza, CancellationToken ct = default) =>
        ExecuteAsync("mpk", ct, () => Tools.ResultJson(_data.Mpk.Search(fraza).Select(m => new MpkDto(m.Code, m.Name, m.Active))));

    private Task<string> SupplierAsync([Description("NIP sprzedawcy z faktury.")] string nip, CancellationToken ct = default) =>
        ExecuteAsync("dostawca", ct, () =>
        {
            if (ScopeError(nip) is { } error) return error;
            var supplier = _data.Suppliers.Find(nip);
            return Tools.ResultJson(supplier is null
                ? new SupplierDto(_invoice.Seller.Nip, _invoice.Seller.Name, false, null)
                : new SupplierDto(supplier.Nip, supplier.Name, supplier.Known,
                    supplier.Rule is { } r ? new RuleDto(r.Account, r.Mpk, r.Category) : null));
        });

    private Task<string> HistoryAsync(
        [Description("NIP sprzedawcy z faktury.")] string nip,
        [Description("Opcjonalna fraza zawężająca opisy dekretacji, np. transport.")] string? fraza = null,
        CancellationToken ct = default) =>
        ExecuteAsync("historia_dostawcy", ct, () =>
        {
            if (ScopeError(nip) is { } error) return error;
            return Tools.ResultJson(_data.History.For(nip, fraza)
                .Select(w => new HistoryEntryDto(w.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), w.Description, w.Account, w.Mpk)));
        });

    private string? ScopeError(string nip) =>
        Nip.Normalize(nip) == Nip.Normalize(_invoice.Seller.Nip)
            ? null
            : Tools.ResultJson(new ToolErrorDto($"NIP {nip} spoza zakresu: narzędzie obsługuje tylko sprzedawcę bieżącej faktury (NIP {_invoice.Seller.Nip})."));

    private async Task<string> ExecuteAsync(string name, CancellationToken ct, Func<string> execute)
    {
        using var span = Telemetry.Source.StartActivity($"narzedzie.{name}", ActivityKind.Internal, _parent);
        span?.SetTag("narzedzie", name);
        span?.SetTag("faktura", _invoice.Number);

        try
        {
            if (_slowdowns?.For(name) is { } delay)
            {
                span?.SetTag("opoznienie.s", delay.TotalSeconds);
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _cancellation);
                await Task.Delay(delay, linked.Token).ConfigureAwait(false);
            }
            _cancellation.ThrowIfCancellationRequested();

            var result = execute();
            span?.SetTag("wynik.bajty", (long)Encoding.UTF8.GetByteCount(result));
            return result;
        }
        catch (Exception e)
        {
            span?.SetStatus(ActivityStatusCode.Error, e.Message);
            throw;
        }
    }
}
