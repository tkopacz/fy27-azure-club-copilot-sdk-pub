using Microsoft.Copilot;
using Microsoft.Copilot.Rpc;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace AzureClub.Shared;

/// <summary>Sekcje promptu systemowego w trybie <c>customize</c>: tożsamość i zasady, bez zdejmowania zasad bezpieczeństwa.</summary>
public static class SystemPrompt
{
    public static SystemMessageConfig Customize(string identity, string? guidelines = null)
    {
        var sections = new Dictionary<SystemMessageSection, SectionOverride>
        {
            [SystemMessageSection.Identity] = new() { Action = SectionOverrideAction.Replace, Content = identity },
        };
        if (!string.IsNullOrWhiteSpace(guidelines))
            sections[SystemMessageSection.Guidelines] = new() { Action = SectionOverrideAction.Append, Content = "\n" + guidelines };
        return new SystemMessageConfig { Mode = SystemMessageMode.Customize, Sections = sections };
    }
}

/// <summary>
/// Jeden <see cref="CopilotClient"/> na proces: tryb <c>Empty</c>, runtime w procesie, katalog modeli Copilot,
/// konto zalogowanego użytkownika (GitHub CLI / Copilot CLI) bez kluczy w repozytorium.
/// </summary>
public sealed class CopilotFactory : IAsyncDisposable
{
    private readonly CopilotClient _client;

    public CopilotFactory(AppOptions options, ILogger? logger = null)
        : this(options, null, logger)
    {
    }

    /// <param name="options">Konfiguracja aplikacji (model, limity, telemetria).</param>
    /// <param name="clientOptions">Własne opcje klienta (np. tryb CodingAgent i połączenie TCP w przykładzie 4); null = tryb Empty, runtime w procesie.</param>
    public CopilotFactory(AppOptions options, CopilotClientOptions? clientOptions, ILogger? logger = null)
    {
        Options = options;
        DataDirectory = options.Model.DataDirectory ?? DefaultDataDirectory();
        Directory.CreateDirectory(DataDirectory);

        if (clientOptions is null)
        {
            RuntimeEnvironment.PrepareInProcessRuntime();
            clientOptions = new CopilotClientOptions
            {
                Mode = CopilotClientMode.Empty,
                Runtime = RuntimeConnection.ForInProcess(DataDirectory),
            };
        }

        if (logger is not null)
        {
            clientOptions.Observability ??= new ClientObservabilityOptions();
            clientOptions.Observability.Logger ??= logger;
        }

        if (!string.IsNullOrWhiteSpace(options.Telemetry.OtlpRuntimeEndpoint) && options.Telemetry.Enabled)
        {
            clientOptions.Observability ??= new ClientObservabilityOptions();
            clientOptions.Observability.Telemetry ??= new TelemetryConfig
            {
                OtlpEndpoint = options.Telemetry.OtlpRuntimeEndpoint,
                SourceName = options.Telemetry.ServiceName,
            };
        }

        _client = new CopilotClient(clientOptions);
    }

    public AppOptions Options { get; }

    public string DataDirectory { get; }

    public CopilotClient Client => _client;

    public static string DefaultDataDirectory() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AzureClub.Examples", "copilot");

    /// <summary>
    /// Opcje sesji: model z konfiguracji, <c>EnableConfigDiscovery = false</c>, jawna allow-lista narzędzi,
    /// <c>OnRequest</c> z domyślną odmową, limit wyniku narzędzia (LargeOutput) i opcjonalny budżet kosztu.
    /// </summary>
    public CreateSessionOptions SessionOptions(IEnumerable<AIFunction> tools, SystemMessageConfig? systemMessage = null,
        Func<PermissionRequest, PermissionInvocation, Task<PermissionDecision>>? onRequest = null,
        IEnumerable<string>? additionalAllowedTools = null)
    {
        var toolList = tools.ToList();
        var options = new CreateSessionOptions
        {
            Model = Options.Model.Name,
            EnableConfigDiscovery = false,
            SystemMessage = systemMessage,
            Tools = new SessionToolOptions
            {
                Definitions = toolList.Cast<AIFunctionDeclaration>().ToList(),
                AvailableTools = toolList.Select(t => t.Name).Concat(additionalAllowedTools ?? []).Distinct().ToList(),
                LargeOutput = new LargeToolOutputConfig
                {
                    Enabled = true,
                    MaxSizeBytes = Options.Limits.LargeOutputBytes,
                    OutputDirectory = Path.Combine(DataDirectory, "large-output"),
                },
            },
            Permissions = new SessionPermissionOptions
            {
                OnRequest = onRequest ?? DenyByDefault,
            },
        };
        if (Options.Limits.SessionAiCreditsBudget is { } budget)
            options.Execution = new SessionExecutionOptions { Limits = new SessionLimitsConfig { MaxAiCredits = budget } };
        return options;
    }

    public static Task<PermissionDecision> DenyByDefault(PermissionRequest request, PermissionInvocation invocation) =>
        Task.FromResult<PermissionDecision>(PermissionDecision.Reject("poza zakresem przykładu"));

    public ValueTask DisposeAsync() => _client.DisposeAsync();
}
