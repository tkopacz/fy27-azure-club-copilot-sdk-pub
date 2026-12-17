using AzureClub.P0.Start;
using Microsoft.Copilot;

namespace P0.Start.Tests;

public sealed class StartArgumentsTests
{
    [Fact]
    public void Defaults_to_all_examples()
    {
        var args = StartArguments.Parse([], environmentToken: null);

        args.Command.ShouldBe(StartCommand.All);
        args.Mode.ShouldBe(CopilotClientMode.Empty);
        args.Runtime.ShouldBe(RuntimeKind.InProcess);
        args.Prompt.ShouldBe(StartArguments.DefaultPrompt(CopilotClientMode.Empty));
    }

    [Theory]
    [InlineData("empty", "w-procesie", CopilotClientMode.Empty, RuntimeKind.InProcess)]
    [InlineData("coding-agent", "potomny", CopilotClientMode.CodingAgent, RuntimeKind.ChildProcess)]
    [InlineData("empty", "serwer", CopilotClientMode.Empty, RuntimeKind.SharedServer)]
    public void Parses_mode_and_runtime(string mode, string runtime, CopilotClientMode expectedMode, RuntimeKind expectedRuntime)
    {
        var args = StartArguments.Parse(["--tryb", mode, "--runtime", runtime, "--token", "t"], environmentToken: null);

        args.Mode.ShouldBe(expectedMode);
        args.Runtime.ShouldBe(expectedRuntime);
    }

    [Fact]
    public void Separate_runtime_demo_can_be_selected()
    {
        var args = StartArguments.Parse(["--demo-osobne", "--tryb", "coding-agent", "--openrouter"], environmentToken: null);
        args.SeparateRuntimesDemo.ShouldBeTrue();
        args.Demo.ShouldBeFalse();
        args.Mode.ShouldBe(CopilotClientMode.CodingAgent);
        args.OpenRouter.ShouldBeTrue();
    }

    [Theory]
    [InlineData("--demo-osobne", "--demo")]
    [InlineData("--demo-osobne", "--runtime", "serwer")]
    [InlineData("--demo-osobne", "--runtime", "potomny")]
    [InlineData("--demo-osobne", "--port", "4400")]
    [InlineData("--demo-osobne", "--host", "localhost")]
    [InlineData("--demo-osobne", "--token", "sekret")]
    [InlineData("serwer", "--demo-osobne")]
    public void Separate_demo_rejects_conflicting_options(params string[] cli)
    {
        Should.Throw<ArgumentException>(() => StartArguments.Parse(cli, "token")).Message.ShouldContain("--demo-osobne");
    }

    [Fact]
    public void Joins_positional_words_into_prompt()
    {
        var args = StartArguments.Parse(["--tryb", "coding-agent", "Co", "jest", "w", "README?"], environmentToken: null);

        args.Prompt.ShouldBe("Co jest w README?");
    }

    [Fact]
    public void Server_command_uses_port_and_generates_token_when_missing()
    {
        var args = StartArguments.Parse(["serwer", "--port", "4500"], environmentToken: null);

        args.Command.ShouldBe(StartCommand.Server);
        args.Port.ShouldBe(4500);
        args.Token.ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public void Shared_server_client_takes_token_from_environment()
    {
        var args = StartArguments.Parse(["--runtime", "serwer"], environmentToken: "z-env");

        args.Token.ShouldBe("z-env");
        args.Host.ShouldBe("127.0.0.1");
        args.Port.ShouldBe(StartArguments.DefaultPort);
    }

    [Fact]
    public void Shared_server_client_without_token_is_rejected()
    {
        var error = Should.Throw<ArgumentException>(() => StartArguments.Parse(["--runtime", "serwer"], environmentToken: null));

        error.Message.ShouldContain("--token");
    }

    [Theory]
    [InlineData("--tryb", "cli")]
    [InlineData("--runtime", "kontener")]
    [InlineData("--port", "abc")]
    [InlineData("--port", "70000")]
    public void Invalid_option_values_are_rejected(string option, string value)
    {
        Should.Throw<ArgumentException>(() => StartArguments.Parse([option, value], environmentToken: null));
    }

    [Fact]
    public void Missing_option_value_is_rejected()
    {
        Should.Throw<ArgumentException>(() => StartArguments.Parse(["--tryb"], environmentToken: null));
    }

    [Theory]
    [InlineData("--help")]
    [InlineData("-h")]
    [InlineData("pomoc")]
    public void Help_is_recognized(string option)
    {
        StartArguments.Parse([option], environmentToken: null).Command.ShouldBe(StartCommand.Help);
    }
}
