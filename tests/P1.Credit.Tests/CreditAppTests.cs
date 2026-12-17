using AzureClub.Credit.Agent;
using AzureClub.Shared;
using Microsoft.Extensions.Configuration;
using Xunit.Abstractions;

namespace AzureClub.P1.Credit.Tests;

public class CreditAppTests
{
    private static IConfiguration BuildConfiguration(params (string Key, string? Value)[] values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value)))
            .Build();

    private static Task<int> Run(TestConsole console, params string[] arguments) =>
        CreditApp.RunAsync(arguments, console, _ => null, BuildConfiguration(("Telemetria:Wlaczona", "false")));

    [Fact]
    public async Task Unknown_option_shows_message_and_usage_with_code_1()
    {
        var console = new TestConsole();

        var code = await Run(console, "--nieznana");

        code.ShouldBe(ExitCode.InvalidArguments);
        console.Output.ShouldContain("Nieznana opcja --nieznana");
        console.Output.ShouldContain("Użycie:");
    }

    [Fact]
    public async Task Help_shows_usage_with_code_0()
    {
        var console = new TestConsole();

        var code = await Run(console, "--pomoc");

        code.ShouldBe(ExitCode.Ok);
        console.Output.ShouldContain("--auto-analityk");
    }

    [Fact]
    public async Task Unknown_application_ends_before_model_starts()
    {
        var console = new TestConsole();

        var code = await Run(console, "W-2026-9999", "--auto-analityk", "uwzględnić 50%");

        code.ShouldBe(ExitCode.InvalidArguments);
        console.Output.ShouldContain("Nie znaleziono wniosku");
        console.Output.ShouldContain("W-2026-0412");
    }

    [Fact]
    public async Task Non_interactive_console_requires_auto_analyst()
    {
        var console = new TestConsole(interactive: false);

        var code = await Run(console, "W-2026-0412");

        code.ShouldBe(ExitCode.InvalidArguments);
        console.Output.ShouldContain("--auto-analityk");
    }

    [Fact]
    public void Applications_are_found_by_wniosek_json_and_relative_paths_resolve_from_repo_root()
    {
        CreditApp.AvailableApplications(CreditApp.ResolveDataDirectory(null)).ShouldContain("W-2026-0412");
        CreditApp.ResolveDataDirectory("dane/kredyt").ShouldBe(Path.Combine(Repo.Root, "dane/kredyt"));
        CreditApp.AvailableApplications(Path.Combine(Repo.Root, "nie-ma-takiego-katalogu")).ShouldBeEmpty();
    }
}

/// <summary>Cały program na prawdziwym modelu (Copilot SDK, tryb Empty): scenariusz 3.10 bez klawiatury.</summary>
[Trait("Category", "Integracja")]
public class CreditAppIntegrationTests(ITestOutputHelper output)
{
    private const string Id = "W-2026-0412";

    private static async Task<(int Code, string Output, string Directory)> RunScenario(string analystAnswer, ITestOutputHelper output)
    {
        var directory = Repo.Out("testy", "p1-" + Guid.NewGuid().ToString("N")[..8]);
        var console = new TestConsole(interactive: false);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Telemetria:Wlaczona"] = "false", ["Kredyt:TuraSekundy"] = "240" })
            .Build();

        var code = await CreditApp.RunAsync(
            [Id, "--auto-analityk", analystAnswer, "--polecenia", $"zgoda {Id}", "--out", directory],
            console, _ => null, configuration);

        output.WriteLine(console.Output);
        return (code, console.Output, directory);
    }

    [Fact]
    public async Task Scenario_3_10_include_50_percent_saves_recommendation_and_audit()
    {
        var (code, text, directory) = await RunScenario("uwzględnić 50%", output);

        code.ShouldBe(ExitCode.Ok, text);
        var recommendation = ResultStore.Load(Path.Combine(directory, "rekomendacja.json"))!;
        recommendation.RequestedScoring.Dti.ShouldBe(51.4m);
        recommendation.RequestedScoring.WithinPolicy.ShouldBeFalse();
        recommendation.AlternativeScoring!.Amount.ShouldBe(250_000m);
        recommendation.AlternativeScoring.Dti.ShouldBe(39.5m);
        recommendation.DecisionBelongsTo.ShouldBe("analityk");
        text.ShouldContain("Decyzja: analityk");
        text.ShouldContain("odmowa hooka");

        var audit = File.ReadAllLines(Path.Combine(directory, "audyt.jsonl")).Select(l => System.Text.Json.JsonDocument.Parse(l).RootElement).ToList();
        audit.ShouldContain(e => e.GetProperty("rodzaj").GetString() == "hook" && e.GetProperty("narzedzie").GetString() == "bik_report" && e.GetProperty("decyzja").GetString() == "deny");
        audit.ShouldContain(e => e.GetProperty("rodzaj").GetString() == "analityk");
        audit.ShouldContain(e => e.GetProperty("rodzaj").GetString() == "host" && e.GetProperty("decyzja").GetString() == "zgoda.zarejestrowana");
        audit.ShouldContain(e => e.GetProperty("rodzaj").GetString() == "narzedzie" && e.GetProperty("narzedzie").GetString() == "bik_report" && e.GetProperty("sukces").GetBoolean());
    }

    [Fact]
    public async Task Variant_do_not_include_gives_DTI_64_5_percent()
    {
        var (code, text, directory) = await RunScenario("nie uwzględniać", output);

        code.ShouldBe(ExitCode.Ok, text);
        var recommendation = ResultStore.Load(Path.Combine(directory, "rekomendacja.json"))!;
        recommendation.RequestedScoring.Dti.ShouldBe(64.5m);
        recommendation.RequestedScoring.WithinPolicy.ShouldBeFalse();
    }
}
