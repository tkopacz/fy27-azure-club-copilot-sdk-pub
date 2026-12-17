using System.Text.Json;
using AzureClub.Shared;
using Microsoft.Copilot;
using Microsoft.Copilot.Rpc;
using Microsoft.Extensions.AI;

namespace P2.Ksef;

/// <summary>Prawdziwe sesje Copilot SDK: jedna na fakturę, skill <c>dekretacja</c>, dziennik zdarzeń, licznik kosztu i budżet.</summary>
public sealed class CopilotSessionFactory(CopilotFactory copilot, SystemMessageConfig systemMessage, string eventLogDirectory) : ISessionFactory
{
    /// <summary>Nazwa wbudowanego narzędzia, którym model ładuje skill; musi być w allow-liście obok narzędzi własnych.</summary>
    public const string SkillTool = "skill";

    public async Task<IAgentSession> CreateAsync(Invoice invoice, IReadOnlyList<AIFunction> tools, CancellationToken ct)
    {
        var options = copilot.SessionOptions(tools, systemMessage, additionalAllowedTools: [SkillTool]);
        options.Skills = new SessionSkillOptions { Directories = [Repo.Skills()], Enabled = true };

        var session = await copilot.Client.CreateSessionAsync(options, ct);
        try
        {
            return new CopilotAgentSession(session, SessionEventLog.Attach(session, eventLogDirectory));
        }
        catch
        {
            await session.DisposeAsync();
            throw;
        }
    }

    private sealed class CopilotAgentSession : IAgentSession
    {
        private readonly CopilotSession _session;
        private readonly CopilotTurnSession _turn;
        private readonly IDisposable _subscription;
        private long _inputTokens;
        private long _outputTokens;
        private long _nanoAiu;
        private long _costMicro;
        private volatile bool _budgetExceeded;

        public CopilotAgentSession(CopilotSession session, SessionEventLog eventLog)
        {
            _session = session;
            _turn = new CopilotTurnSession(session);
            EventLog = eventLog;
            _subscription = session.On<SessionEvent>(HandleEvent);
        }

        public string Id => _session.SessionId;

        public SessionEventLog? EventLog { get; }

        public bool BudgetExceeded => _budgetExceeded;

        public SessionUsage Usage => new(
            Interlocked.Read(ref _inputTokens),
            Interlocked.Read(ref _outputTokens),
            Interlocked.Read(ref _costMicro) / 1_000_000d,
            Interlocked.Read(ref _nanoAiu) / 1e9);

        public Task<T?> SendAsync<T>(string prompt, JsonSerializerOptions json, TimeSpan timeout, CancellationToken ct) =>
            _turn.SendAsync<T>(prompt, json, timeout, ct);

        public Task AbortAsync() => _turn.AbortAsync();

        private void HandleEvent(SessionEvent sessionEvent)
        {
            switch (sessionEvent)
            {
                case AssistantUsageEvent usage:
                    Interlocked.Add(ref _inputTokens, usage.Data.InputTokens ?? 0);
                    Interlocked.Add(ref _outputTokens, usage.Data.OutputTokens ?? 0);
                    Interlocked.Add(ref _costMicro, (long)Math.Round((usage.Data.Cost ?? 0) * 1_000_000));
                    Interlocked.Add(ref _nanoAiu, (long)Math.Round(usage.Data.CopilotUsage?.TotalNanoAiu ?? 0));
                    break;
                case SessionLimitsExhaustedRequestedEvent limit:
                    // Bez odpowiedzi runtime czeka na decyzję: budżet jest twardy, więc anulujemy turę.
                    _budgetExceeded = true;
                    _ = CancelOnBudgetExhaustedAsync(limit.Data.RequestId);
                    break;
            }
        }

        private async Task CancelOnBudgetExhaustedAsync(string requestId)
        {
            try
            {
                await _session.Rpc.Ui.HandlePendingSessionLimitsExhaustedAsync(requestId,
                    new UISessionLimitsExhaustedResponse { Action = UISessionLimitsExhaustedResponseAction.Cancel });
            }
            catch (Exception)
            {
                // Sesja mogła już się zakończyć; tura i tak kończy się limitem czasu albo błędem.
            }
        }

        public async ValueTask DisposeAsync()
        {
            _subscription.Dispose();
            EventLog?.Dispose();
            await _session.DisposeAsync();
        }
    }
}
