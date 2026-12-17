using AzureClub.Shared;
using Microsoft.Copilot;
using Microsoft.Copilot.Rpc;
using Microsoft.Extensions.AI;

namespace AzureClub.P0.Start;

/// <summary>Opcje sesji zależne od trybu klienta.</summary>
public static class SessionSetup
{
    public const string ClockToolName = "podaj_godzine";

    public static CreateSessionOptions Create(StartArguments args, OpenRouterSettings? openRouter = null)
    {
        if (args.OpenRouter && openRouter is null)
            throw new ArgumentException("Wybrano OpenRouter, ale brakuje konfiguracji BYOK.", nameof(openRouter));
        if (!args.OpenRouter && openRouter is not null)
            throw new ArgumentException("Konfiguracja OpenRouter wymaga jawnego wyboru --openrouter.", nameof(openRouter));

        var options = new CreateSessionOptions
        {
            Model = args.Model,
            Permissions = new SessionPermissionOptions { OnRequest = ReadOnlyPolicy.OnRequest },
        };

        if (openRouter is not null)
        {
            const string ProviderName = "openrouter";
            const string ModelAlias = "selected-model";
            options.Model = $"{ProviderName}/{ModelAlias}";
            options.GitHub = new SessionGitHubOptions { Capi = new Microsoft.Copilot.CapiSessionOptions { Enabled = false } };
            options.Inference = new SessionInferenceOptions
            {
                Providers = [new Microsoft.Copilot.NamedProviderConfig
                {
                    Name = ProviderName, Type = "openai", BaseUrl = "https://openrouter.ai/api/v1",
                    WireApi = "completions", ApiKey = openRouter.ApiKey,
                }],
                Models = [new Microsoft.Copilot.ProviderModelConfig { Id = ModelAlias, Provider = ProviderName, WireModel = openRouter.Model }],
            };
        }

        if (args.Mode == CopilotClientMode.Empty)
        {
            // Empty: model widzi tylko narzędzia z jawnej allow-listy; bez konfiguracji z dysku (instrukcje, MCP, skille).
            AIFunction clock = Tools.Define(ClockToolName, "Podaje bieżącą datę i godzinę lokalną komputera.",
                () => DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz"));
            options.EnableConfigDiscovery = false;
            options.Tools = new SessionToolOptions
            {
                Definitions = [clock],
                AvailableTools = [ClockToolName],
            };
        }

        // CodingAgent: wbudowane narzędzia Copilot CLI (odczyt plików, powłoka, zapis) — każde użycie przechodzi przez OnRequest.
        return options;
    }

    public static ResumeSessionOptions Resume(CreateSessionOptions options) => new()
    {
        Model = options.Model,
        GitHub = options.GitHub,
        Inference = options.Inference,
        EnableConfigDiscovery = options.EnableConfigDiscovery,
        Tools = options.Tools,
        Permissions = options.Permissions,
    };
}

/// <summary>Polityka zgód przykładu: wolno czytać, wszystko inne (zapis, powłoka, sieć, MCP) jest odrzucane.</summary>
public static class ReadOnlyPolicy
{
    public static PermissionDecision Decide(PermissionRequest request) => request switch
    {
        PermissionRequestRead => PermissionDecision.ApproveOnce(),
        _ => PermissionDecision.Reject($"przykład 00 pozwala tylko na odczyt (żądanie: {request.Kind})"),
    };

    public static Task<PermissionDecision> OnRequest(PermissionRequest request, PermissionInvocation invocation)
    {
        Console.WriteLine($"  [zgoda] {request.Kind}: {(request is PermissionRequestRead ? "zatwierdzone" : "odrzucone")}");
        return Task.FromResult(Decide(request));
    }
}
