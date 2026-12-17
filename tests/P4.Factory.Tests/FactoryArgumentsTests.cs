namespace AzureClub.P4.Factory.Tests;

public sealed class FactoryArgumentsTests
{
    [Fact]
    public void Headers_defaults_to_container_backend_and_demo_order()
    {
        var arguments = FactoryArguments.Parse(["naglowki"]);

        arguments.Command.ShouldBe("naglowki");
        arguments.Backend.ShouldBe("kontener");
        arguments.OrderText.ShouldContain("Content-Security-Policy");
        arguments.OrderText.ShouldContain("Strict-Transport-Security");
        arguments.OrderText.ShouldContain("X-Content-Type-Options");
        arguments.OrderText.ShouldContain("Bez wspólnego kodu między usługami");
    }

    [Fact]
    public void Options_can_have_value_after_space_or_equals_sign()
    {
        var arguments = FactoryArguments.Parse(["naglowki", "--backend", "chmura", "--repo=contoso/contoso-sklep", "--galaz", "dev",
            "--uslugi", "catalog, cart", "--bez-widoku", "--limit-minut=45"]);

        arguments.Backend.ShouldBe("chmura");
        arguments.Repo.ShouldBe("contoso/contoso-sklep");
        arguments.Branch.ShouldBe("dev");
        arguments.Services.ShouldBe(["catalog", "cart"]);
        arguments.NoLiveView.ShouldBeTrue();
        arguments.TimeLimitMinutes.ShouldBe(45);
    }

    [Fact]
    public void Custom_order_replaces_demo_order()
    {
        var arguments = FactoryArguments.Parse(["wlasne", "--zlecenie", "Dodaj logowanie żądań."]);

        arguments.OrderText.ShouldBe("Dodaj logowanie żądań.");
    }

    [Theory]
    [InlineData("--backend", "docker")]
    [InlineData("--limit-minut", "abc")]
    [InlineData("--limit-minut", "0")]
    [InlineData("--nieznana", "x")]
    public void Invalid_options_give_readable_error(string option, string value)
    {
        var error = Should.Throw<FormatException>(() => FactoryArguments.Parse(["naglowki", option, value]));

        error.Message.ShouldContain(option);
    }

    [Fact]
    public void Command_without_order_is_rejected()
    {
        var error = Should.Throw<FormatException>(() => FactoryArguments.Parse(["wlasne"]).OrderText);

        error.Message.ShouldContain("--zlecenie");
    }

    [Fact]
    public void Missing_option_value_is_error()
    {
        Should.Throw<FormatException>(() => FactoryArguments.Parse(["naglowki", "--backend"])).Message.ShouldContain("--backend");
    }

    [Fact]
    public void Cleanup_and_help_do_not_require_order()
    {
        FactoryArguments.Parse(["sprzatnij"]).Command.ShouldBe("sprzatnij");
        FactoryArguments.Parse(["--help"]).Help.ShouldBeTrue();
        FactoryArguments.Parse([]).Help.ShouldBeTrue();
    }
}
