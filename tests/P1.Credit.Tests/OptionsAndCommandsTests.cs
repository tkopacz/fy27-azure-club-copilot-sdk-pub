namespace AzureClub.P1.Credit.Tests;

public class RunOptionsTests
{
    private static string? NoEnvironment(string _) => null;

    [Fact]
    public void Application_number_alone_gives_interactive_mode()
    {
        var options = RunOptions.Parse(["W-2026-0412"], NoEnvironment);

        options.ApplicationId.ShouldBe("W-2026-0412");
        options.AutoAnalyst.ShouldBeNull();
        options.Commands.ShouldBeNull();
        options.Help.ShouldBeFalse();
    }

    [Fact]
    public void Automated_scenario_flags_are_recognized()
    {
        var options = RunOptions.Parse(
            ["W-2026-0412", "--auto-analityk", "uwzględnić 50%", "--polecenia", "zgoda W-2026-0412; koniec", "--tura=240", "--out", "x"],
            NoEnvironment);

        options.AutoAnalyst.ShouldBe("uwzględnić 50%");
        options.Commands.ShouldBe(["zgoda W-2026-0412", "koniec"]);
        options.TurnSeconds.ShouldBe(240);
        options.OutputDirectory.ShouldBe("x");
    }

    [Fact]
    public void Environment_variables_work_and_flags_override_them()
    {
        string? Environment(string name) => name switch
        {
            "P1_AUTO_ANALITYK" => "nie uwzględniać",
            "P1_POLECENIA" => "zgoda W-2026-0412",
            _ => null,
        };

        var fromEnvironment = RunOptions.Parse([], Environment);
        fromEnvironment.AutoAnalyst.ShouldBe("nie uwzględniać");
        fromEnvironment.Commands.ShouldBe(["zgoda W-2026-0412"]);

        var withFlag = RunOptions.Parse(["--auto-analityk", "uwzględnić 50%"], Environment);
        withFlag.AutoAnalyst.ShouldBe("uwzględnić 50%");
    }

    [Theory]
    [InlineData("--nieznana")]
    [InlineData("--auto-analityk")]
    [InlineData("--tura=abc")]
    [InlineData("--tura=0")]
    public void Invalid_options_end_with_message(string argument)
    {
        Should.Throw<InvalidArgumentsException>(() => RunOptions.Parse([argument], NoEnvironment));
    }

    [Fact]
    public void Two_application_numbers_is_an_error()
    {
        Should.Throw<InvalidArgumentsException>(() => RunOptions.Parse(["W-1", "W-2"], NoEnvironment));
    }
}

public class CommandParserTests
{
    [Theory]
    [InlineData("zgoda W-2026-0412", "W-2026-0412")]
    [InlineData("  ZGODA   W-2026-0412 ", "W-2026-0412")]
    [InlineData("zgoda", null)]
    public void Consent_with_application_number(string text, string? expected)
    {
        CommandParser.Parse(text).ShouldBe(new ConsentCommand(expected));
    }

    [Theory]
    [InlineData("koniec")]
    [InlineData("exit")]
    public void Exit(string text) => CommandParser.Parse(text).ShouldBeOfType<ExitCommand>();

    [Theory]
    [InlineData("pomoc")]
    [InlineData("?")]
    public void Help(string text) => CommandParser.Parse(text).ShouldBeOfType<HelpCommand>();

    [Theory]
    [InlineData("")]
    [InlineData("zgoda W-1 W-2")]
    [InlineData("zatwierdź")]
    public void Everything_else_is_unknown(string text) => CommandParser.Parse(text).ShouldBeOfType<UnknownCommand>();

    [Fact]
    public void Command_script_ends_with_null()
    {
        var script = new CommandScript(["a", "b"]);

        script.Next("").ShouldBe("a");
        script.Next("").ShouldBe("b");
        script.Next("").ShouldBeNull();
    }
}
