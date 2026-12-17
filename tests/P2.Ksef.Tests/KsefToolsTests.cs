using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace P2.Ksef.Tests;

public class KsefToolsTests
{
    private static readonly KsefReferenceData Data = TestData.Ksef;

    private static KsefTools Tools(string invoiceNumber, Slowdowns? slowdowns = null, CancellationToken cancellation = default) =>
        new(Data, TestData.Invoice(invoiceNumber), default, slowdowns, cancellation);

    private static async Task<string> Invoke(KsefTools tools, string name, params (string Name, object? Value)[] arguments)
    {
        var tool = tools.Functions.Single(n => n.Name == name);
        var result = await tool.InvokeAsync(new AIFunctionArguments(arguments.ToDictionary(a => a.Name, a => a.Value)));
        return result switch
        {
            string text => text,
            JsonElement { ValueKind: JsonValueKind.String } element => element.GetString()!,
            _ => JsonSerializer.Serialize(result),
        };
    }

    [Fact]
    public void Four_read_only_tools_with_SkipPermission()
    {
        var tools = Tools("FA/2026/11/0147").Functions;

        tools.Select(n => n.Name).ShouldBe(["plan_kont", "mpk", "dostawca", "historia_dostawcy"]);
        tools.ShouldAllBe(n => n.AdditionalProperties.ContainsKey("skip_permission"));
    }

    [Fact]
    public async Task Chart_of_accounts_finds_account_by_phrase_and_shows_successor_of_retired_account()
    {
        var tools = Tools("FA/2026/11/0152");

        var licenses = JsonDocument.Parse(await Invoke(tools, "plan_kont", ("fraza", "subskrypcje i licencje"))).RootElement;
        licenses.EnumerateArray().First().GetProperty("konto").GetString().ShouldBe("402-03");

        var retired = JsonDocument.Parse(await Invoke(tools, "plan_kont", ("fraza", "402-09"))).RootElement.EnumerateArray().Single();
        retired.GetProperty("aktywne").GetBoolean().ShouldBeFalse();
        retired.GetProperty("nastepca").GetString().ShouldBe("402-01");
        retired.GetProperty("mpkWymagane").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task Chart_of_accounts_returns_at_most_10_items_and_no_match_is_empty_list()
    {
        var tools = Tools("FA/2026/11/0147");

        JsonDocument.Parse(await Invoke(tools, "plan_kont", ("fraza", ""))).RootElement.GetArrayLength().ShouldBe(10);
        (await Invoke(tools, "plan_kont", ("fraza", "zzzzzz"))).ShouldBe("[]");
    }

    [Fact]
    public async Task Mpk_also_shows_inactive_with_flag()
    {
        var tools = Tools("FA/2026/11/0147");

        var it = JsonDocument.Parse(await Invoke(tools, "mpk", ("fraza", "dział IT"))).RootElement.EnumerateArray().First();
        it.GetProperty("kod").GetString().ShouldBe("IT");

        var marketing = JsonDocument.Parse(await Invoke(tools, "mpk", ("fraza", "marketing"))).RootElement.EnumerateArray().Single();
        marketing.GetProperty("kod").GetString().ShouldBe("MARKETING-2025");
        marketing.GetProperty("aktywne").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task New_supplier_has_no_rule_and_known_supplier_has_supplier_data()
    {
        var wingtip = TestData.Invoice("FA/2026/11/0147").Seller;
        var unknown = JsonDocument.Parse(await Invoke(Tools("FA/2026/11/0147"), "dostawca", ("nip", wingtip.Nip))).RootElement;
        unknown.GetProperty("znany").GetBoolean().ShouldBeFalse();
        unknown.TryGetProperty("regulaDomyslna", out _).ShouldBeFalse();

        var tailspin = TestData.Invoice("FA/2026/11/0152").Seller;
        var known = JsonDocument.Parse(await Invoke(Tools("FA/2026/11/0152"), "dostawca", ("nip", tailspin.Nip))).RootElement;
        known.GetProperty("znany").GetBoolean().ShouldBeTrue();
        known.GetProperty("nazwa").GetString().ShouldBe("Tailspin Serwis sp. z o.o.");
    }

    [Fact]
    public async Task History_returns_entries_newest_first_and_phrase_narrows_result()
    {
        var tools = Tools("FA/2026/11/0152");
        var nip = TestData.Invoice("FA/2026/11/0152").Seller.Nip;

        var entries = JsonDocument.Parse(await Invoke(tools, "historia_dostawcy", ("nip", nip), ("fraza", null))).RootElement.EnumerateArray().ToList();

        entries.Count.ShouldBe(15);
        entries.ShouldAllBe(w => w.GetProperty("konto").GetString() == "402-09");
        entries.Select(w => w.GetProperty("data").GetString()).ShouldBe(entries.Select(w => w.GetProperty("data").GetString()).OrderByDescending(d => d));

        var narrowed = JsonDocument.Parse(await Invoke(tools, "historia_dostawcy", ("nip", nip), ("fraza", "marzec 2025"))).RootElement;
        narrowed.GetArrayLength().ShouldBeInRange(1, 3);
    }

    [Fact]
    public async Task Northwind_Logistyka_history_has_500_entries_and_exceeds_LargeOutput_limit()
    {
        var invoice = TestData.Invoice("FA/2026/11/0160");

        var result = await Invoke(Tools("FA/2026/11/0160"), "historia_dostawcy", ("nip", invoice.Seller.Nip), ("fraza", null));

        JsonDocument.Parse(result).RootElement.GetArrayLength().ShouldBe(500);
        System.Text.Encoding.UTF8.GetByteCount(result).ShouldBeGreaterThan(2000 * 10);
    }

    [Fact]
    public async Task Tools_see_only_supplier_of_current_invoice()
    {
        var foreignNip = TestData.Invoice("FA/2026/11/0160").Seller.Nip;
        var tools = Tools("FA/2026/11/0147");

        var history = await Invoke(tools, "historia_dostawcy", ("nip", foreignNip), ("fraza", null));
        var supplier = await Invoke(tools, "dostawca", ("nip", foreignNip));

        JsonDocument.Parse(history).RootElement.GetProperty("blad").GetString().ShouldNotBeNull().ShouldContain("NIP");
        JsonDocument.Parse(supplier).RootElement.GetProperty("blad").GetString().ShouldNotBeNull().ShouldContain("NIP");
    }

    [Fact]
    public async Task Each_call_creates_child_span_of_invoice_span()
    {
        var spans = new List<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "AzureClub.Examples",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = spans.Add,
        };
        ActivitySource.AddActivityListener(listener);

        using var invoiceSpan = AzureClub.Shared.Telemetry.Source.StartActivity("faktura-test")!;
        var tools = new KsefTools(Data, TestData.Invoice("FA/2026/11/0160"), invoiceSpan.Context, null, default);
        var nip = TestData.Invoice("FA/2026/11/0160").Seller.Nip;

        await Invoke(tools, "plan_kont", ("fraza", "transport"));
        await Invoke(tools, "mpk", ("fraza", "logistyka"));
        await Invoke(tools, "dostawca", ("nip", nip));
        await Invoke(tools, "historia_dostawcy", ("nip", nip), ("fraza", null));

        var children = spans.Where(s => s.ParentId == invoiceSpan.Id).ToList();
        children.Select(s => s.OperationName).ShouldBe(
            ["narzedzie.plan_kont", "narzedzie.mpk", "narzedzie.dostawca", "narzedzie.historia_dostawcy"]);
        children.Last().GetTagItem("faktura").ShouldBe("FA/2026/11/0160");
        ((long)children.Last().GetTagItem("wynik.bajty")!).ShouldBeGreaterThan(20000);
    }

    [Theory]
    [InlineData("historia_dostawcy=90s", "historia_dostawcy", 90)]
    [InlineData("historia_dostawcy=2m", "historia_dostawcy", 120)]
    [InlineData("mpk=1500ms", "mpk", 1.5)]
    [InlineData("mpk=7", "mpk", 7)]
    public void Slowdown_parses_name_and_duration(string text, string tool, double seconds)
    {
        Slowdowns.Parse(text).For(tool).ShouldBe(TimeSpan.FromSeconds(seconds));
        Slowdowns.Parse(text).For("inne").ShouldBeNull();
    }

    [Theory]
    [InlineData("historia_dostawcy")]
    [InlineData("historia_dostawcy=abc")]
    [InlineData("nie_ma_takiego=5s")]
    public void Slowdown_rejects_invalid_notation(string text) =>
        Should.Throw<ArgumentException>(() => Slowdowns.Parse(text));

    [Fact]
    public async Task Slowed_tool_ends_on_cancellation_not_after_90_seconds()
    {
        using var source = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
        var tools = Tools("FA/2026/11/0160", Slowdowns.Parse("historia_dostawcy=90s"), source.Token);
        var nip = TestData.Invoice("FA/2026/11/0160").Seller.Nip;
        var stopwatch = Stopwatch.StartNew();

        await Should.ThrowAsync<OperationCanceledException>(() => Invoke(tools, "historia_dostawcy", ("nip", nip), ("fraza", null)));

        stopwatch.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(10));
    }
}
