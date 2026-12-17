using AzureClub.Tickets.Data;
using AzureClub.Tickets.Storage;
using AzureClub.Tickets.Tools;

namespace P3.Tickets.Tests;

public class ShopToolsTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(AzureClub.Shared.Repo.Out("testy-p3"), Guid.NewGuid().ToString("N") + ".db");
    private readonly ShopData _data = ShopData.Load();

    private ShopTools Tools() => new(_data, new ReturnsRegistry(new SqliteDatabase(_dbPath)));

    public void Dispose() => SqliteDatabase.DeleteFile(_dbPath);

    [Fact]
    public void LookupOrder_returns_own_order_of_logged_in_customer()
    {
        var result = Tools().LookupOrder("anna", 4711);

        result.Found.ShouldBeTrue();
        result.Order!.Id.ShouldBe(4711);
        result.Order.Status.ShouldBe("dostarczone");
    }

    [Theory]
    [InlineData("anna", 5120)]
    [InlineData("piotr", 4711)]
    [InlineData("piotr", 4712)]
    public void LookupOrder_someone_elses_order_is_not_found_without_any_data(string userId, int orderId)
    {
        var result = Tools().LookupOrder(userId, orderId);

        result.Found.ShouldBeFalse();
        result.Order.ShouldBeNull();
        result.Message.ShouldBe("nie znaleziono");
    }

    [Fact]
    public void LookupOrder_nonexistent_order_looks_the_same_as_someone_elses()
    {
        var tools = Tools();

        tools.LookupOrder("anna", 99999).ShouldBe(tools.LookupOrder("anna", 5120));
    }

    [Fact]
    public void KbSearch_returns_at_most_three_articles_with_fragment()
    {
        var results = Tools().KbSearch("zwrot uszkodzonej przesyłki");

        results.Count.ShouldBeInRange(1, 3);
        results[0].Title.ShouldBe("Zwrot uszkodzonej przesyłki");
        results.ShouldAllBe(w => w.Fragment.Length > 0 && w.Fragment.Length <= 300);
    }

    [Fact]
    public void KbSearch_without_hits_returns_empty_list()
    {
        Tools().KbSearch("zażółć gęślą jaźń xyzzy").ShouldBeEmpty();
    }

    [Fact]
    public void CreateReturn_registers_return_first_number_is_RMA_0412()
    {
        var result = Tools().CreateReturn("anna", 4711, "paczka uszkodzona");

        result.Rma.ShouldBe("RMA-0412");
        result.Status.ShouldBe("zarejestrowany");
    }

    [Fact]
    public void CreateReturn_for_same_order_is_idempotent()
    {
        var tools = Tools();

        var first = tools.CreateReturn("anna", 4711, "paczka uszkodzona");
        var second = tools.CreateReturn("anna", 4711, "jeszcze raz");

        second.Rma.ShouldBe(first.Rma);
        second.Status.ShouldBe("juz_zgloszony");
    }

    [Fact]
    public void CreateReturn_someone_elses_order_creates_no_return()
    {
        var tools = Tools();

        var result = tools.CreateReturn("piotr", 4711, "to nie moje");

        result.Rma.ShouldBeNull();
        result.Status.ShouldBe("nie_znaleziono");
        tools.CreateReturn("anna", 4711, "moje").Rma.ShouldBe("RMA-0412");
    }

    [Fact]
    public void Customer_tool_set_has_three_tools_without_add_note_and_create_return_requires_consent()
    {
        var tools = Tools().ForCustomer("anna");

        tools.Select(n => n.Name).ShouldBe(["lookup_order", "kb_search", "create_return"]);
        SkipsPermission(tools.Single(n => n.Name == "create_return")).ShouldBeFalse();
        tools.Where(n => n.Name != "create_return").All(SkipsPermission).ShouldBeTrue();
    }

    private static bool SkipsPermission(Microsoft.Extensions.AI.AIFunction n) =>
        n.AdditionalProperties.TryGetValue("skip_permission", out var v) && v is true;
}
