namespace P2.Ksef.Tests;

public class KsefArgumentsTests
{
    [Fact]
    public void Parses_all_options()
    {
        var a = KsefArguments.Parse(["--inbox", "dane/ksef/inbox", "--rownolegle", "4", "--spowolnij", "historia_dostawcy=90s",
            "--limit-tury", "2.5", "--tylko", "FA/2026/11/0147, FA/2026/11/0152", "--wyjscie", "out2", "--logi"]);

        a.Inbox.ShouldBe("dane/ksef/inbox");
        a.Parallelism.ShouldBe(4);
        a.Slowdowns.ShouldBe(["historia_dostawcy=90s"]);
        a.TurnTimeout.ShouldBe(TimeSpan.FromSeconds(2.5));
        a.Only.ShouldBe(["FA/2026/11/0147", "FA/2026/11/0152"]);
        a.Output.ShouldBe("out2");
        a.Logs.ShouldBeTrue();
    }

    [Fact]
    public void No_options_means_defaults_from_configuration()
    {
        var a = KsefArguments.Parse([]);

        a.Parallelism.ShouldBeNull();
        a.TurnTimeout.ShouldBeNull();
        a.Slowdowns.ShouldBeEmpty();
        a.Logs.ShouldBeFalse();
    }

    [Theory]
    [InlineData("--rownolegle", "0")]
    [InlineData("--rownolegle", "abc")]
    [InlineData("--limit-tury", "-1")]
    [InlineData("--nieznana", "x")]
    [InlineData("--inbox")]
    [InlineData("--spowolnij", "foo")]
    [InlineData("--spowolnij", "historia_dostawcy=abc")]
    [InlineData("--spowolnij", "nie_ma_takiego=5s")]
    public void Invalid_arguments_report_readable_error(params string[] arguments) =>
        Should.Throw<ArgumentException>(() => KsefArguments.Parse(arguments));
}
