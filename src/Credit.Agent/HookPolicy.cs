using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using AzureClub.Shared;
using Microsoft.Copilot;

namespace AzureClub.Credit.Agent;

public sealed record HookDecision(bool Allow, string? Reason = null)
{
    public static HookDecision Allowed { get; } = new(true);

    public static HookDecision Deny(string reason) => new(false, reason);
}

/// <summary>
/// Zakres narzędzi agenta w danym trybie: persony i ich narzędzia oraz narzędzia koordynatora.
/// Jedno źródło prawdy dla definicji sesji (allow-lista, persony) i dla obrony w głąb w hooku <c>OnPreToolUse</c>.
/// </summary>
public static class AgentScope
{
    public const string DocumentsPersona = "dokumenty";
    public const string PolicyPersona = "polityka";

    /// <summary>Wbudowane narzędzie delegacji do sub-agentów (persony); w trybie Empty musi być na allow-liście.</summary>
    public const string Task = "task";

    /// <summary>Wbudowane narzędzie pytania użytkownika (natywne <c>interaction</c>); tylko w trybie <c>Konsola</c>.</summary>
    public const string AskUser = "ask_user";

    /// <summary>Wbudowane narzędzie ładujące skill <c>polityka-kredytowa</c> (w trybie Empty musi być na allow-liście).</summary>
    public const string Skill = "skill";

    public const string SkillName = "polityka-kredytowa";

    public static IReadOnlyList<string> Personas(CreditAgent.Mode mode) =>
        mode == CreditAgent.Mode.Console ? [DocumentsPersona, PolicyPersona] : [DocumentsPersona];

    public static IReadOnlyList<string> PersonaTools(string persona) => persona switch
    {
        DocumentsPersona => [CreditTools.ListDocsName, CreditTools.ReadDocName],
        PolicyPersona => [CreditTools.CreditScoreName],
        _ => [],
    };

    /// <summary>Narzędzia koordynatora (bez narzędzi person, które są przed nim ukryte).</summary>
    public static IReadOnlyList<string> CoordinatorTools(CreditAgent.Mode mode) =>
        mode == CreditAgent.Mode.Console
            ? [Task, AskUser, Skill, CreditTools.BikReportName, CreditTools.ConsentRegistryName]
            : [Task, Skill];

    /// <summary>Wszystkie narzędzia zdefiniowane w sesji (własne): persony i koordynator.</summary>
    public static IReadOnlyList<string> OwnTools(CreditAgent.Mode mode) =>
        mode == CreditAgent.Mode.Console
            ?
            [
                CreditTools.ListDocsName, CreditTools.ReadDocName, CreditTools.CreditScoreName,
                CreditTools.BikReportName, CreditTools.ConsentRegistryName,
            ]
            : [CreditTools.ListDocsName, CreditTools.ReadDocName];
}

/// <summary>
/// Hooki sesji: <c>OnPreToolUse</c> (zgoda BIK + zakres narzędzi persony/koordynatora, audyt decyzji), <c>OnPostToolUse</c> (audyt narzędzi)
/// i <c>OnSubagentStop</c> (audyt person). Każda odmowa jest zapisywana, a jej identyfikator wywołania — rozpoznawalny jako odmowa, nie błąd narzędzia.
/// </summary>
public sealed class HookPolicy(CreditAgent.Mode mode, string applicationId, CustomerConsents consents, Audit audit, AgentSpans? spans = null)
{
    public const string NoConsentReason = "Brak zarejestrowanej zgody klienta na zapytanie BIK.";

    private readonly ConcurrentDictionary<string, string> _denials = new();

    /// <summary>Identyfikatory wywołań odrzuconych przez hook (odmowa to oczekiwane zachowanie, nie błąd narzędzia).</summary>
    public IReadOnlyCollection<string> Denials => _denials.Keys.ToList();

    public bool IsDenied(string callId) => _denials.ContainsKey(callId);

    /// <summary>Decyzja dla wywołania narzędzia; <paramref name="persona"/> puste = koordynator.</summary>
    public HookDecision Evaluate(string? persona, string tool, JsonElement? arguments = null)
    {
        if (string.IsNullOrEmpty(persona))
        {
            if (!AgentScope.CoordinatorTools(mode).Contains(tool))
                return HookDecision.Deny($"Narzędzie „{tool}” jest poza zakresem koordynatora w trybie {CreditAgent.ModeName(mode)}.");

            if (tool == CreditTools.BikReportName && !consents.HasBikConsent(applicationId))
                return HookDecision.Deny(NoConsentReason);

            if (tool == AgentScope.Task)
            {
                var type = PersonaType(arguments);
                if (type is null || !AgentScope.Personas(mode).Contains(type))
                    return HookDecision.Deny($"Persona „{type}” jest niedostępna w trybie {CreditAgent.ModeName(mode)} (dostępne: {string.Join(", ", AgentScope.Personas(mode))}).");
            }

            return HookDecision.Allowed;
        }

        return AgentScope.PersonaTools(persona).Contains(tool)
            && AgentScope.Personas(mode).Contains(persona)
            ? HookDecision.Allowed
            : HookDecision.Deny($"Persona „{persona}” nie ma dostępu do narzędzia „{tool}”.");
    }

    public SessionHooks Handlers() => new()
    {
        OnPreToolUse = (e, _) =>
        {
            var persona = string.IsNullOrEmpty(e.AgentType) ? null : e.AgentType;
            var decision = Evaluate(persona, e.ToolName, e.ToolArgs);
            audit.Hook(persona, e.ToolName, e.ToolCallId, e.ToolArgs?.GetRawText(), decision.Allow ? "allow" : "deny", decision.Reason);
            spans?.StartTool(e.ToolCallId ?? "", e.ToolName, persona, decision.Allow);
            if (decision.Allow) return Task.FromResult<PreToolUseHookOutput?>(null);

            _denials[e.ToolCallId ?? ""] = decision.Reason ?? "odmowa";
            spans?.StopTool(e.ToolCallId ?? "", success: false);
            return Task.FromResult<PreToolUseHookOutput?>(new PreToolUseHookOutput
            {
                PermissionDecision = "deny",
                PermissionDecisionReason = decision.Reason,
            });
        },
        OnPostToolUse = (e, _) =>
        {
            var persona = string.IsNullOrEmpty(e.AgentType) ? null : e.AgentType;
            audit.Tool(persona, e.ToolName, e.ToolCallId, e.ToolArgs?.GetRawText(), e.ToolResult?.GetRawText(), success: true);
            spans?.StopTool(e.ToolCallId ?? "", success: true);
            return Task.FromResult<PostToolUseHookOutput?>(null);
        },
        OnPostToolUseFailure = (e, _) =>
        {
            var persona = string.IsNullOrEmpty(e.AgentType) ? null : e.AgentType;
            audit.Tool(persona, e.ToolName, e.ToolCallId, e.ToolArgs?.GetRawText(), e.Error, success: false);
            spans?.StopTool(e.ToolCallId ?? "", success: false);
            return Task.FromResult<PostToolUseFailureHookOutput?>(null);
        },
        OnSubagentStart = (e, _) =>
        {
            spans?.StartPersona(e.AgentName);
            return Task.FromResult<SubagentStartHookOutput?>(null);
        },
        OnSubagentStop = (e, _) =>
        {
            audit.Persona(e.AgentName, e.StopReason, e.Response?.Length ?? 0);
            spans?.StopPersona(e.AgentName);
            return Task.FromResult<SubagentStopHookOutput?>(null);
        },
    };

    private static string? PersonaType(JsonElement? arguments) =>
        arguments is { ValueKind: JsonValueKind.Object } obj
        && obj.TryGetProperty("agent_type", out var type)
        && type.ValueKind == JsonValueKind.String
            ? type.GetString()
            : null;
}

/// <summary>
/// Spany agenta: <c>wniosek.ocena</c> (tura) → <c>persona.*</c> → <c>narzedzie.*</c>. Hooki są asynchroniczne, więc rodzic jest ustawiany jawnie
/// (kontekst tury albo aktywnej persony), a nie przez <c>Activity.Current</c>.
/// </summary>
public sealed class AgentSpans(string applicationId)
{
    private readonly ConcurrentDictionary<string, Activity> _tools = new();
    private readonly ConcurrentDictionary<string, Activity> _personas = new();
    private Activity? _turn;

    public Activity? StartTurn(string name)
    {
        var span = Telemetry.Source.StartActivity(name, ActivityKind.Internal);
        span?.SetTag("wniosek.id", applicationId);
        _turn = span;
        return span;
    }

    public void StopTurn(string status)
    {
        var span = Interlocked.Exchange(ref _turn, null);
        span?.SetTag("tura.status", status);
        span?.Dispose();
    }

    public void StartPersona(string persona)
    {
        var parent = _turn?.Context ?? default;
        var span = Telemetry.Source.StartActivity($"persona.{persona}", ActivityKind.Internal, parent);
        if (span is null) return;
        span.SetTag("wniosek.id", applicationId);
        span.SetTag("persona", persona);
        _personas[persona] = span;
    }

    public void StopPersona(string persona)
    {
        if (_personas.TryRemove(persona, out var span)) span.Dispose();
    }

    public void StartTool(string callId, string tool, string? persona, bool allowed)
    {
        var parent = persona is not null && _personas.TryGetValue(persona, out var personaSpan)
            ? personaSpan.Context
            : _turn?.Context ?? default;
        var span = Telemetry.Source.StartActivity($"narzedzie.{tool}", ActivityKind.Internal, parent);
        if (span is null) return;
        span.SetTag("wniosek.id", applicationId);
        span.SetTag("narzedzie", tool);
        if (persona is not null) span.SetTag("persona", persona);
        span.SetTag("hook.decyzja", allowed ? "allow" : "deny");
        _tools[callId] = span;
    }

    public void StopTool(string callId, bool success)
    {
        if (!_tools.TryRemove(callId, out var span)) return;
        span.SetTag("sukces", success);
        span.Dispose();
    }
}
