using AzureClub.Shared;
using AzureClub.Tickets.Storage;
using AzureClub.Tickets.Tools;
using Microsoft.Copilot;
using Microsoft.Copilot.Rpc;
using Microsoft.Extensions.AI;

namespace AzureClub.Tickets.Ahp;

/// <summary>
/// Dokłada do sesji tworzonych i wznawianych przez klienta AHP to, czego host nie zna: prompt konsultanta, narzędzia
/// (w tym <c>add_note</c>), <c>OnRequest</c> z domyślną odmową i listę otwartych eskalacji w kontekście.
/// W trybie Empty konfiguracja musi zawierać <c>Tools.AvailableTools</c>, inaczej runtime odrzuca sesję.
/// </summary>
public sealed class AhpSessionConfiguration(Notes notes, Escalations escalations, string model, string consultantPrompt)
{
    public void ConfigureCreate(CreateSessionOptions config, HostSessionAuthentication authentication) =>
        Configure(config, authentication);

    public void ConfigureResume(ResumeSessionOptions config, HostSessionAuthentication authentication) =>
        Configure(config, authentication);

    private void Configure(SessionOptionsBase config, HostSessionAuthentication authentication)
    {
        if (authentication is not HostSessionAuthenticationCustom { Identity: { Length: > 0 } identity })
            throw new InvalidOperationException("Sesje przez AHP są dostępne tylko dla uwierzytelnionego konsultanta.");

        var tools = new ConsultantTools(notes, escalations, identity).Tools();
        config.State ??= new SessionStateOptions();
        config.Model ??= model;
        // EnableConfigDiscovery zostaje taki, jak ustawił host: AHP odrzuca sesję, która zmienia to ustawienie hosta.
        config.SystemMessage = BuildSystemMessage();
        config.Tools ??= new SessionToolOptions();
        config.Tools.Definitions = tools.Cast<AIFunctionDeclaration>().ToList();
        config.Tools.AvailableTools = tools.Select(n => n.Name).ToList();
        config.Permissions ??= new SessionPermissionOptions();
        config.Permissions.OnRequest = CopilotFactory.DenyByDefault;
    }

    private SystemMessageConfig BuildSystemMessage()
    {
        // Powód i streszczenie to tekst wpisany przez klienta: nie trafia do promptu systemowego, tylko do wyniku narzędzia pokaz_eskalacje.
        var open = escalations.ListOpen();
        var list = open.Count == 0
            ? "Brak otwartych eskalacji."
            : "Otwarte eskalacje (sessionId):\n" + string.Join('\n', open.Select(e => $"- {e.SessionId}"));
        return SystemPrompt.Customize(consultantPrompt, list);
    }
}
