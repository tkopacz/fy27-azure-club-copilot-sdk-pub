using System.Diagnostics;
using AzureClub.Credit.Domain;
using AzureClub.Shared;
using Microsoft.Copilot;
using Microsoft.Extensions.AI;

namespace AzureClub.Credit.Agent;

/// <summary>
/// Agent kredytowy wspólny dla przykładów 1 i 5 (3.13): prompty, skill, narzędzia, hooki audytu i walidator cytatów są wspólne,
/// a tryb zmienia wyłącznie zestaw person i narzędzi oraz sposób obsługi pytań do analityka.
/// </summary>
public sealed class CreditAgent
{
    /// <summary><c>Konsola</c> — przykład 1 (persony dokumenty i polityka, BIK, pytania przez <c>ask_user</c>); <c>Analiza</c> — przykład 5 (persona dokumenty, pytania otwarte).</summary>
    public enum Mode
    {
        Console,
        Analysis,
    }

    /// <summary>Dotychczasowa (polska) nazwa trybu w audycie i komunikatach: <c>Konsola</c> / <c>Analiza</c>.</summary>
    internal static string ModeName(Mode mode) => mode switch
    {
        Mode.Console => "Konsola",
        Mode.Analysis => "Analiza",
        _ => mode.ToString(),
    };

    private readonly CopilotFactory _factory;
    private readonly CreditServices _services;
    private readonly IAnalyst? _analyst;
    private readonly string _promptsDirectory;
    private readonly string? _skillsDirectory;
    private int _sessionCount;

    /// <param name="factory">Jeden <see cref="CopilotFactory"/> na proces.</param>
    /// <param name="services">Dokumenty, polityka, BIK, zgody.</param>
    /// <param name="mode">Tryb pracy (wybierany raz).</param>
    /// <param name="audit">Dziennik audytu wspólny dla sesji agenta; null = dziennik tylko w pamięci.</param>
    /// <param name="analyst">Wymagany w trybie <c>Konsola</c> (odpowiada na <c>ask_user</c>); w <c>Analiza</c> ignorowany.</param>
    /// <param name="promptsDirectory">Domyślnie <c>prompts</c> obok biblioteki (kopiowane z projektu).</param>
    /// <param name="skillsDirectory">Katalog ze skillami; domyślnie <c>skills/</c> repozytorium (skill <c>polityka-kredytowa</c>).</param>
    public CreditAgent(CopilotFactory factory, CreditServices services, Mode mode, Audit? audit = null, IAnalyst? analyst = null,
        string? promptsDirectory = null, string? skillsDirectory = null)
    {
        if (mode == Mode.Console && analyst is null)
            throw new ArgumentNullException(nameof(analyst), "Tryb Konsola wymaga analityka odpowiadającego na pytania agenta.");

        _factory = factory;
        _services = services;
        ActiveMode = mode;
        Audit = audit ?? new Audit();
        _analyst = mode == Mode.Console ? analyst : null;
        _promptsDirectory = promptsDirectory ?? Path.Combine(AppContext.BaseDirectory, "prompts");
        _skillsDirectory = skillsDirectory;
    }

    public Mode ActiveMode { get; }

    public Audit Audit { get; }

    public CreditServices Services => _services;

    /// <summary>Liczba otwartych dotąd sesji Copilot (do testów: wznowiony proces nie otwiera sesji ponownie).</summary>
    public int SessionCount => Volatile.Read(ref _sessionCount);

    /// <summary>Tryb <c>Analiza</c>: sesja, jedna tura, <see cref="AnalysisResult"/> sprawdzony walidatorem cytatów; sesja zamykana po turze.</summary>
    public async Task<TurnResult<AnalysisResult>> AnalyzeAsync(string applicationId, CancellationToken ct = default)
    {
        if (ActiveMode != Mode.Analysis)
            throw new InvalidOperationException("AnalizujAsync wymaga trybu Analiza (w trybie Konsola użyj OtworzSesjeAsync i OcenAsync).");

        await using var session = await OpenSessionAsync(applicationId, ct);
        return await session.AnalyzeAsync(ct);
    }

    /// <summary>Otwiera sesję koordynatora dla wniosku (każde wywołanie to nowa sesja Copilot, zliczana w <see cref="SessionCount"/>).</summary>
    public async Task<AgentSession> OpenSessionAsync(string applicationId, CancellationToken ct = default)
    {
        _services.Documents.Application(applicationId);

        var registry = new ToolCallRecorder();
        var state = new AnalystState();
        var spans = new AgentSpans(applicationId);
        var policy = new HookPolicy(ActiveMode, applicationId, _services.Consents, Audit, spans);
        var tools = CreateTools(applicationId, registry, state);

        var options = _factory.SessionOptions(tools, CreateSystemPrompt(applicationId), additionalAllowedTools: ExtraAllowed());
        options.Agents = CreatePersonas();
        options.Skills = new SessionSkillOptions
        {
            Enabled = true,
            Directories = [_skillsDirectory ?? Repo.Skills()],
            IncludedBuiltinSkills = [],
        };
        options.Hooks = new SessionHookOptions { Handlers = policy.Handlers() };
        if (ActiveMode == Mode.Console)
            options.Interaction = new SessionInteractionOptions { OnUserInputRequest = (task, _) => HandleQuestion(task, state, ct) };

        var session = await _factory.Client.CreateSessionAsync(options, ct);
        Interlocked.Increment(ref _sessionCount);
        SessionEventLog? log = null;
        try
        {
            log = SessionEventLog.Attach(session, Repo.Out("zdarzenia"));
            Audit.Host("sesja.otwarta", $"{ModeName(ActiveMode)}; wniosek {applicationId}; sesja {session.SessionId}");
            return new AgentSession(this, session, log, registry, policy, spans, state, applicationId, _factory.Options.Limits.TurnTimeoutSeconds);
        }
        catch
        {
            // sesja jest już otwarta w CLI, a wywołujący nie dostanie obiektu do zwolnienia
            log?.Dispose();
            await session.DisposeAsync();
            throw;
        }
    }

    internal Validator CreateValidator() => new(_services.Documents, _services.Policy);

    private List<AIFunction> CreateTools(string applicationId, ToolCallRecorder registry, AnalystState state)
    {
        var tools = new List<AIFunction>
        {
            registry.Wrap(CreditTools.ListDocs(_services.Documents, applicationId)),
            registry.Wrap(CreditTools.ReadDoc(_services.Documents, applicationId)),
        };

        if (ActiveMode == Mode.Console)
        {
            tools.Add(registry.Wrap(CreditTools.CreditScore(_services.Documents, applicationId, _services.Policy, registry, () => state.BusinessShare)));
            tools.Add(registry.Wrap(CreditTools.BikReport(_services.Bik, _services.Consents, applicationId)));
            tools.Add(registry.Wrap(CreditTools.ConsentRegistry(_services.Consents, applicationId)));
        }

        return tools;
    }

    private IEnumerable<string> ExtraAllowed() =>
        ActiveMode == Mode.Console ? [AgentScope.Task, AgentScope.AskUser, AgentScope.Skill] : [AgentScope.Task, AgentScope.Skill];

    private SystemMessageConfig CreateSystemPrompt(string applicationId)
    {
        var sections = PromptSections.Split(Prompts.Load("koordynator", _promptsDirectory));
        var identity = sections["Tożsamość"];
        var rules = sections["Zasady wspólne"] + "\n\n" + DescribeApplication(applicationId) + "\n\n" + sections[ActiveMode == Mode.Console ? "Konsola" : "Analiza"];
        return SystemPrompt.Customize(identity, rules);
    }

    /// <summary>Dane wniosku z systemu wniosków (nie z dokumentów): kwota, okres, oprocentowanie i data wniosku.</summary>
    private string DescribeApplication(string applicationId)
    {
        var w = _services.Documents.Application(applicationId);
        var pl = System.Globalization.CultureInfo.GetCultureInfo("pl-PL");
        return $"""
            # Dane wniosku {w.Id}

            Te dane pochodzą z systemu wniosków (nie z dokumentów) i są stałe: nie pytaj o nie analityka.
            - kwota wniosku: {w.Amount.ToString("N0", pl)} zł
            - okres kredytu: {w.TermMonths} miesięcy
            - oprocentowanie: {w.InterestRate.ToString("0.0#", pl)}% rocznie ({w.InterestRateType})
            - data wniosku: {w.ApplicationDate:yyyy-MM-dd}
            - cel: {w.Purpose}
            """.Replace("\r\n", "\n");
    }

    private SessionAgentOptions CreatePersonas()
    {
        var personas = new List<CustomAgentConfig>
        {
            new()
            {
                Name = AgentScope.DocumentsPersona,
                Description = "Wyszukuje dochody, zobowiązania i daty w dokumentach wniosku (fakty z dosłownymi cytatami)",
                Prompt = Prompts.Load("dokumenty", _promptsDirectory),
                Tools = [.. AgentScope.PersonaTools(AgentScope.DocumentsPersona)],
                Skills = [AgentScope.SkillName],
            },
        };

        if (ActiveMode == Mode.Console)
        {
            personas.Add(new CustomAgentConfig
            {
                Name = AgentScope.PolicyPersona,
                Description = "Zestawia fakty z polityką kredytową i uruchamia scoring credit_score (kwota wniosku i alternatywna)",
                Prompt = Prompts.Load("polityka", _promptsDirectory),
                Tools = [.. AgentScope.PersonaTools(AgentScope.PolicyPersona)],
                Skills = [AgentScope.SkillName],
            });
        }

        // narzędzia person są ukryte przed koordynatorem: tylko persona może czytać dokumenty i liczyć scoring
        var hidden = AgentScope.OwnTools(ActiveMode)
            .Except(AgentScope.CoordinatorTools(ActiveMode))
            .ToList();
        return new SessionAgentOptions
        {
            Definitions = personas,
            Default = new DefaultAgentConfig { ExcludedTools = hidden },
        };
    }

    private async Task<UserInputResponse> HandleQuestion(UserInputRequest task, AnalystState state, CancellationToken sessionCt)
    {
        // pytanie kończy się przy anulowaniu sesji (otwarcia) albo bieżącej tury (np. Ctrl+C w konsoli)
        using var combined = CancellationTokenSource.CreateLinkedTokenSource(sessionCt, state.TurnToken);
        var options = task.Choices?.ToList() ?? [];

        string answer;
        using (state.WaitingForAnalyst())
            answer = await _analyst!.AnswerAsync(new AnalystQuestion(task.Question, options), combined.Token);

        Audit.AnalystAnswer(task.Question, answer);
        if (AnalystDecisions.BusinessShare(answer) is { } share)
            state.BusinessShare = share;
        return new UserInputResponse { Answer = answer, WasFreeform = !options.Contains(answer) };
    }

    /// <summary>
    /// Stan sesji związany z analitykiem: udział dochodu z działalności (wymusza <c>credit_score</c>), token bieżącej tury
    /// i czas oczekiwania na odpowiedź człowieka (nie wlicza się do limitu tury).
    /// </summary>
    internal sealed class AnalystState
    {
        private readonly object _lock = new();
        private int _pending;
        private long _start;
        private TimeSpan _completed;

        public decimal? BusinessShare { get; set; }

        public CancellationToken TurnToken { get; set; }

        /// <summary>Łączny czas, przez jaki agent czekał na odpowiedź analityka (łącznie z trwającym pytaniem).</summary>
        public TimeSpan Waiting
        {
            get
            {
                lock (_lock)
                    return _pending > 0 ? _completed + Stopwatch.GetElapsedTime(_start) : _completed;
            }
        }

        public IDisposable WaitingForAnalyst()
        {
            lock (_lock)
            {
                if (_pending++ == 0) _start = Stopwatch.GetTimestamp();
            }
            return new Completion(this);
        }

        private void Complete()
        {
            lock (_lock)
            {
                if (--_pending == 0) _completed += Stopwatch.GetElapsedTime(_start);
            }
        }

        private sealed class Completion(AnalystState state) : IDisposable
        {
            private int _completed;

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _completed, 1) == 0) state.Complete();
            }
        }
    }
}

/// <summary>Sesja koordynatora dla jednego wniosku: tury typowane z walidatorem, rejestr wywołań i dziennik zdarzeń.</summary>
public sealed class AgentSession : IAsyncDisposable
{
    private readonly CreditAgent _agent;
    private readonly CopilotSession _session;
    private readonly HookPolicy _hooks;
    private readonly AgentSpans _spans;
    private readonly string _applicationId;
    private readonly TimeSpan _turnLimit;
    private readonly CreditAgent.AnalystState _state;

    internal AgentSession(CreditAgent agent, CopilotSession session, SessionEventLog log, ToolCallRecorder registry,
        HookPolicy hooks, AgentSpans spans, CreditAgent.AnalystState state, string applicationId, int turnSeconds)
    {
        _agent = agent;
        _session = session;
        Log = log;
        Registry = registry;
        _hooks = hooks;
        _spans = spans;
        _state = state;
        _applicationId = applicationId;
        _turnLimit = TimeSpan.FromSeconds(turnSeconds);
    }

    public string ApplicationId => _applicationId;

    public string SessionId => _session.SessionId;

    /// <summary>Wywołania narzędzi (argumenty i wyniki) z tej sesji — podstawa walidacji liczb scoringu.</summary>
    public ToolCallRecorder Registry { get; }

    public SessionEventLog Log { get; }

    public Audit Audit => _agent.Audit;

    /// <summary>Tryb <c>Konsola</c>: ocena wniosku → <see cref="Recommendation"/> sprawdzona walidatorem (3.9).</summary>
    public Task<TurnResult<Recommendation>> EvaluateAsync(CancellationToken ct = default) =>
        ContinueAsync($"Ocenić wniosek {_applicationId} według polityki kredytowej. Wynik: Rekomendacja (JSON).", ct);

    /// <summary>Kolejna tura oceny w tej samej sesji (np. „Zgoda na BIK zarejestrowana; uzupełnić ocenę.”).</summary>
    public Task<TurnResult<Recommendation>> ContinueAsync(string command, CancellationToken ct = default)
    {
        RequireMode(CreditAgent.Mode.Console);
        var validator = _agent.CreateValidator();
        return TurnAsync<Recommendation>(command, r => validator.Check(r, _applicationId, Registry), "wniosek.ocena", ct);
    }

    /// <summary>Tryb <c>Analiza</c>: <see cref="AnalysisResult"/> sprawdzony walidatorem cytatów.</summary>
    public Task<TurnResult<AnalysisResult>> AnalyzeAsync(CancellationToken ct = default)
    {
        RequireMode(CreditAgent.Mode.Analysis);
        var validator = _agent.CreateValidator();
        return TurnAsync<AnalysisResult>(
            $"Przeanalizować dokumenty wniosku {_applicationId} (bez BIK i scoringu). Wynik: WynikAnalizy (JSON).",
            a => validator.Check(a, _applicationId), "wniosek.analiza", ct);
    }

    /// <summary>
    /// Tura z dowolnym typem wyniku. Odmowa hooka jest oczekiwanym zachowaniem (nie błędem narzędzia);
    /// błędem tury są dopiero niepowodzenia narzędzi niezwiązane z odmową hooka.
    /// </summary>
    public async Task<TurnResult<T>> TurnAsync<T>(string prompt, Func<T, IReadOnlyList<string>> validate, string turnSpan = "wniosek.ocena", CancellationToken ct = default)
    {
        var before = Log.ToolCalls.Count;
        _agent.Audit.Host("tura.start", turnSpan);
        _spans.StartTurn(turnSpan);

        var status = "wyjatek";
        _state.TurnToken = ct;
        try
        {
            var turn = await new NoAnalystTimeout(new CopilotTurnSession(_session), _state)
                .TurnAsync(prompt, Json.Options, _turnLimit, validate, null, ct);

            var errors = Log.ToolCalls.Skip(before)
                .Where(w => !w.Success && !_hooks.IsDenied(w.CallId))
                .Select(w => $"{w.ToolName}: błąd narzędzia")
                .ToList();
            if (errors.Count > 0) turn = turn.WithToolErrors(errors);

            status = turn.Status.DisplayName();
            _agent.Audit.Host("tura.koniec", $"{turnSpan}: {status}{(turn.Errors.Count > 0 ? "; " + string.Join(" | ", turn.Errors) : "")}");
            return turn;
        }
        finally
        {
            _spans.StopTurn(status);
        }
    }

    public async ValueTask DisposeAsync()
    {
        Log.Dispose();
        await _session.DisposeAsync();
    }

    private void RequireMode(CreditAgent.Mode required)
    {
        if (_agent.ActiveMode != required)
            throw new InvalidOperationException($"Operacja wymaga trybu {CreditAgent.ModeName(required)}, a agent działa w trybie {CreditAgent.ModeName(_agent.ActiveMode)}.");
    }
}
