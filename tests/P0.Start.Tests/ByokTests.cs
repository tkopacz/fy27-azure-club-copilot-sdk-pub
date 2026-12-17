using AzureClub.P0.Start;
using AzureClub.Shared;
using Microsoft.Copilot;

namespace P0.Start.Tests;

public sealed class ByokTests
{
    [Fact]
    public void Default_session_uses_sdk_github_authentication_without_byok()
    {
        var args = StartArguments.Parse([], "server-token");
        var options = SessionSetup.Create(args);
        var resumed = SessionSetup.Resume(options);
        var defaults = new CreateSessionOptions();

        args.OpenRouter.ShouldBeFalse();
        options.Model.ShouldBe("auto");
        System.Text.Json.JsonSerializer.Serialize(options.GitHub).ShouldBe(System.Text.Json.JsonSerializer.Serialize(defaults.GitHub));
        System.Text.Json.JsonSerializer.Serialize(options.Inference).ShouldBe(System.Text.Json.JsonSerializer.Serialize(defaults.Inference));
        resumed.GitHub.ShouldBeSameAs(options.GitHub);
        resumed.Inference.ShouldBeSameAs(options.Inference);
    }

    [Fact]
    public void Selecting_openrouter_without_settings_does_not_fall_back_to_github()
    {
        var args = StartArguments.Parse(["--openrouter"], null);
        Should.Throw<ArgumentException>(() => SessionSetup.Create(args)).Message.ShouldContain("OpenRouter");
    }

    [Fact]
    public void Openrouter_settings_cannot_override_github_without_explicit_selection()
    {
        var args = StartArguments.Parse([], null);
        Should.Throw<ArgumentException>(() => SessionSetup.Create(args, new OpenRouterSettings("test-key", "test/model")));
    }

    [Fact]
    public void Openrouter_can_be_selected_explicitly()
    {
        var args = StartArguments.Parse(["--openrouter", "--model", "openai/gpt-4o-mini"], null);

        args.Model.ShouldBe("openai/gpt-4o-mini");
        args.OpenRouter.ShouldBeTrue();
    }

    [Fact]
    public void Provider_and_tool_configuration_are_supplied_again_on_resume()
    {
        var args = StartArguments.Parse(["--openrouter", "--model", "openai/gpt-6-luna"], null);
        var created = SessionSetup.Create(args, new OpenRouterSettings("test-key", args.Model));
        var resumed = SessionSetup.Resume(created);

        created.GitHub!.Capi!.Enabled.ShouldBe(false);
        var provider = created.Inference!.Providers!.Single();
        provider.Name.ShouldBe("openrouter");
        provider.BaseUrl.ShouldBe("https://openrouter.ai/api/v1");
        provider.WireApi.ShouldBe("completions");
        provider.ApiKey.ShouldBe("test-key");
        var model = created.Inference.Models!.ShouldHaveSingleItem();
        model.Provider.ShouldBe(provider.Name);
        model.WireModel.ShouldBe("openai/gpt-6-luna");
        created.Model.ShouldBe($"{model.Provider}/{model.Id}");
        resumed.Model.ShouldBe(created.Model);
        resumed.Inference.ShouldBeSameAs(created.Inference);
        resumed.GitHub.ShouldBeSameAs(created.GitHub);
        resumed.Tools.ShouldBeSameAs(created.Tools);
        resumed.Permissions.ShouldBeSameAs(created.Permissions);
    }

    [Fact]
    public async Task Runtime_creates_a_session_with_the_registered_openrouter_model()
    {
        RuntimeEnvironment.PrepareInProcessRuntime();
        var root = Path.Combine(Path.GetTempPath(), $"p0-byok-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var args = StartArguments.Parse(["--openrouter", "--model", "openai/gpt-6-luna"], null);
            var options = SessionSetup.Create(args, new OpenRouterSettings("test-key", args.Model));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await using var client = new CopilotClient(ClientSetup.ForRun(args, root));
            await client.StartAsync(timeout.Token);
            await using var session = await client.CreateSessionAsync(options, timeout.Token);
            session.SessionId.ShouldNotBeNullOrWhiteSpace();
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void Environment_overrides_file_and_explicit_model_overrides_both()
    {
        var root = Path.Combine(Path.GetTempPath(), $"p0-test-{Guid.NewGuid():N}");
        var project = Path.Combine(root, "src", "P0.Start");
        Directory.CreateDirectory(project);
        try
        {
            File.WriteAllText(Path.Combine(project, ".env"), "# lokalnie\nOPENROUTER_API_KEY='file-key'\nOPENROUTER_MODEL=file/model\n");
            var args = StartArguments.Parse(["--openrouter", "--model", "explicit/model"], null);
            var settings = OpenRouterSettings.Load(args, root, name => name == "OPENROUTER_API_KEY" ? "env-key" : null);
            settings.ApiKey.ShouldBe("env-key");
            settings.Model.ShouldBe("explicit/model");
            var fileSettings = OpenRouterSettings.Load(StartArguments.Parse(["--openrouter"], null), root, _ => null);
            fileSettings.ApiKey.ShouldBe("file-key");
            fileSettings.Model.ShouldBe("file/model");
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void Missing_key_or_model_fails_before_starting_a_session()
    {
        var args = StartArguments.Parse(["--openrouter"], null);
        Should.Throw<ArgumentException>(() => OpenRouterSettings.Load(args, Path.GetTempPath(), _ => null)).Message.ShouldContain("OPENROUTER_API_KEY");
        Should.Throw<ArgumentException>(() => OpenRouterSettings.Load(args, Path.GetTempPath(), name => name == "OPENROUTER_API_KEY" ? "key" : null)).Message.ShouldContain("OPENROUTER_MODEL");
    }
}
