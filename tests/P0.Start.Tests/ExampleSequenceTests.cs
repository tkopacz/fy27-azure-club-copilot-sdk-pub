using AzureClub.P0.Start;
using Microsoft.Copilot;

namespace P0.Start.Tests;

public sealed class ExampleSequenceTests
{
    [Fact]
    public void All_examples_can_be_selected_without_a_server()
    {
        var args = StartArguments.Parse(["--wszystkie"], null);

        args.Command.ShouldBe(StartCommand.All);
        args.Token.ShouldBeNull();
    }

    [Fact]
    public async Task Runs_all_examples_in_order_with_byok_as_one_explicit_step()
    {
        var args = StartArguments.Parse(["--wszystkie", "--openrouter", "--model", "vendor/model"], null);
        var seen = new List<StartArguments>();
        var output = new StringWriter();
        var active = false;
        var code = await ExampleSequence.RunAsync(args, output, async (example, ct) =>
        {
            active.ShouldBeFalse();
            active = true;
            await Task.Yield();
            seen.Add(example);
            active = false;
            return 0;
        }, CancellationToken.None);

        code.ShouldBe(0);
        seen.Select(x => x.Runtime).ShouldBe([RuntimeKind.InProcess, RuntimeKind.ChildProcess, RuntimeKind.InProcess, RuntimeKind.InProcess, RuntimeKind.InProcess]);
        seen.Select(x => x.Mode).ShouldBe([CopilotClientMode.Empty, CopilotClientMode.Empty, CopilotClientMode.Empty, CopilotClientMode.CodingAgent, CopilotClientMode.Empty]);
        seen.Select(x => x.Demo).ShouldBe([true, false, false, false, false]);
        seen.Select(x => x.SeparateRuntimesDemo).ShouldBe([false, true, false, false, false]);
        seen.Select(x => x.OpenRouter).ShouldBe([false, false, false, false, true]);
        seen.Take(4).All(x => x.Model == "auto").ShouldBeTrue();
        seen.Last().Model.ShouldBe("vendor/model");
        output.ToString().ShouldContain("Zakończono wybrane przykłady.");
    }

    [Fact]
    public async Task Stops_after_a_failed_example()
    {
        var args = StartArguments.Parse(["--wszystkie"], "token");
        var calls = 0;
        var output = new StringWriter();
        var code = await ExampleSequence.RunAsync(args, output, (example, ct) => Task.FromResult(++calls == 2 ? 3 : 0), CancellationToken.None);

        code.ShouldBe(3);
        calls.ShouldBe(2);
        output.ToString().ShouldContain("przerywam pokaz");
        output.ToString().ShouldNotContain("Zakończono wybrane przykłady.");
    }

    [Fact]
    public async Task Default_sequence_runs_github_examples_and_reports_skipped_byok()
    {
        var args = StartArguments.Parse([], null);
        var seen = new List<StartArguments>();
        var output = new StringWriter();
        var code = await ExampleSequence.RunAsync(args, output, (example, ct) =>
        {
            seen.Add(example);
            return Task.FromResult(0);
        }, CancellationToken.None);

        code.ShouldBe(0);
        seen.Count.ShouldBe(4);
        seen.All(x => !x.OpenRouter && x.Runtime != RuntimeKind.SharedServer).ShouldBeTrue();
        seen[0].Demo.ShouldBeTrue();
        seen[1].SeparateRuntimesDemo.ShouldBeTrue();
        output.ToString().ShouldContain("OpenRouter");
        output.ToString().ShouldContain("pominięto");
    }

    [Theory]
    [InlineData("--wszystkie", "--demo")]
    [InlineData("--wszystkie", "--tryb", "empty")]
    [InlineData("--wszystkie", "--runtime", "serwer")]
    [InlineData("--wszystkie", "--port", "4401")]
    [InlineData("--wszystkie", "--host", "localhost")]
    [InlineData("--wszystkie", "--token", "sekret")]
    [InlineData("--wszystkie", "pytanie")]
    [InlineData("serwer", "--wszystkie")]
    public void All_rejects_conflicting_options(params string[] cli)
    {
        Should.Throw<ArgumentException>(() => StartArguments.Parse(cli, "token")).Message.ShouldContain("--wszystkie");
    }
}
