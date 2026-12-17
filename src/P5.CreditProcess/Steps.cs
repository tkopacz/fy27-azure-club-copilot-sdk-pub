using System.Diagnostics;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using AzureClub.Credit.Agent;
using AzureClub.Shared;

namespace AzureClub.P5.CreditProcess;

/// <summary>Opis sprawy dla pisarza: wyłącznie okoliczności jakościowe, bez liczb (liczby wstawia kod).</summary>
public sealed record LetterContext(string ApplicationId, string Purpose, IReadOnlyList<string> Circumstances);

public sealed record LetterText([property: JsonPropertyName("tekst")] string Text);

/// <summary>Kroki z udziałem modelu; testy workflow podstawiają fałszywą implementację bez Copilot.</summary>
public interface IAgentSteps
{
    Task<AnalysisResult> AnalyzeDocumentsAsync(string applicationId, CancellationToken ct);

    Task<AppraisalReading> ReadAppraisalAsync(string applicationId, CancellationToken ct);

    Task<string> WriteSpecialTermsAsync(LetterContext context, CancellationToken ct);

    Task<string> WriteRejectionReasonAsync(LetterContext context, CancellationToken ct);
}

/// <summary>Implementacja na modelu z katalogu Copilot: <see cref="CreditAgent"/> w trybie Analiza i własne, krótkie sesje pozostałych kroków.</summary>
public sealed class CopilotSteps(CopilotFactory factory, CreditServices services, ProcessStore store, Audit audit, string? promptsDirectory = null) : IAgentSteps
{
    public const string AnalysisStep = "AnalizaDokumentow";
    public const string AppraisalStep = "Operat";
    public const string ContractStep = "ProjektUmowy";
    public const string LetterStep = "PismoOdmowne";

    private readonly string _promptsDirectory = promptsDirectory ?? Path.Combine(AppContext.BaseDirectory, "prompts");
    private readonly CreditAgent _agent = new(factory, services, CreditAgent.Mode.Analysis, audit);

    public CreditAgent Agent => _agent;

    // Ponowienia tury po błędzie narzędzia/walidacji modelu (lub wyniku niekompletnego); licznik sesji liczy wykonania kroku, nie próby.
    private static async Task<TurnResult<T>> Retry<T>(Func<Task<TurnResult<T>>> turn, Func<T, bool>? complete = null, int attempts = 3)
    {
        var result = await turn();
        for (var i = 1; i < attempts && !(result.Ok && result.Value is { } w && (complete?.Invoke(w) ?? true)); i++)
            result = await turn();
        return result;
    }

    public async Task<AnalysisResult> AnalyzeDocumentsAsync(string applicationId, CancellationToken ct)
    {
        store.RecordSession(applicationId, AnalysisStep);
        // Zapisana decyzja analityka o udziale dochodu z działalności zakłada, że dochód z działalności został odczytany.
        var needsBusiness = services.Decisions(applicationId).BusinessShare() is not null;
        var turn = await Retry(() => _agent.AnalyzeAsync(applicationId, ct),
            a => !needsBusiness || a.Incomes.Any(d => d.Kind == AzureClub.Credit.Domain.IncomeKind.Business));
        return turn.Ok && turn.Value is { } result
            ? result
            : throw new InvalidOperationException($"Analiza dokumentów nieudana: {turn.Status.DisplayName()}; {string.Join("; ", turn.Errors)}");
    }

    public async Task<AppraisalReading> ReadAppraisalAsync(string applicationId, CancellationToken ct)
    {
        var documents = services.Documents;
        var narrowed = documents.Narrow("D5");
        var tools = new[]
        {
            CreditTools.ListDocs(narrowed, applicationId),
            CreditTools.ReadDoc(narrowed, applicationId),
        };
        var prompt = Prompts.Load("operat", _promptsDirectory);
        var options = factory.SessionOptions(tools, SystemPrompt.Customize("Odczytujesz wartość rynkową z operatu szacunkowego (D5) dla procesu kredytowego Contoso Bank.", prompt));

        store.RecordSession(applicationId, AppraisalStep);
        await using var session = await factory.Client.CreateSessionAsync(options, ct);
        using var log = SessionEventLog.Attach(session, Repo.Out("zdarzenia"));
        var turn = await session.TurnAsync<AppraisalReading>(
            "Odczytaj wartość rynkową nieruchomości z operatu D5 bieżącego wniosku.",
            Json.Options,
            TimeSpan.FromSeconds(factory.Options.Limits.TurnTimeoutSeconds),
            Validate(documents, applicationId),
            log,
            ct);
        return turn.Ok && turn.Value is { } result
            ? result
            : throw new InvalidOperationException($"Odczyt operatu nieudany: {turn.Status.DisplayName()}; {string.Join("; ", turn.Errors)}");
    }

    public Task<string> WriteSpecialTermsAsync(LetterContext context, CancellationToken ct) =>
        WriteAsync(ContractStep, "projekt-umowy", "Piszesz akapit warunków szczególnych projektu umowy kredytu hipotecznego Contoso Bank.", context, ct);

    public Task<string> WriteRejectionReasonAsync(LetterContext context, CancellationToken ct) =>
        WriteAsync(LetterStep, "pismo-odmowne", "Piszesz uzasadnienie odmowy kredytu hipotecznego Contoso Bank.", context, ct);

    internal static Func<AppraisalReading, IReadOnlyList<string>> Validate(Documents documents, string applicationId)
    {
        var quote = Validators.QuoteOnPage<AppraisalReading>(documents, applicationId, o => [o.Source]);
        return reading =>
        {
            var errors = quote(reading).ToList();
            if (reading.Source.DocId != "D5")
                errors.Add("Źródłem wartości musi być dokument D5.");
            var digits = new string(reading.Source.Quote.Where(char.IsDigit).ToArray());
            var expected = decimal.Truncate(reading.MarketValue).ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (reading.MarketValue <= 0 || !digits.Contains(expected, StringComparison.Ordinal))
                errors.Add("Wartość rynkowa musi występować w cytacie.");
            return errors;
        };
    }

    internal static IReadOnlyList<string> NoDigits(LetterText text) =>
        string.IsNullOrWhiteSpace(text.Text) ? ["Tekst jest pusty."]
        : text.Text.Any(char.IsDigit) ? ["Tekst zawiera cyfry; liczby i daty wstawia kod, usuń je."]
        : [];

    private async Task<string> WriteAsync(string step, string promptFile, string identity, LetterContext context, CancellationToken ct)
    {
        var prompt = Prompts.Load(promptFile, _promptsDirectory);
        var options = factory.SessionOptions([], SystemPrompt.Customize(identity, prompt));

        store.RecordSession(context.ApplicationId, step);
        await using var session = await factory.Client.CreateSessionAsync(options, ct);
        using var log = SessionEventLog.Attach(session, Repo.Out("zdarzenia"));
        var description = $"Cel kredytu: {context.Purpose}.\nOkoliczności:\n" + string.Join("\n", context.Circumstances.Select(o => "- " + o));
        var turn = await session.TurnAsync<LetterText>(description, Json.Options, TimeSpan.FromSeconds(factory.Options.Limits.TurnTimeoutSeconds), NoDigits, log, ct);
        return turn.Ok && turn.Value is { } result
            ? result.Text.Trim()
            : throw new InvalidOperationException($"{step}: tura nieudana: {turn.Status.DisplayName()}; {string.Join("; ", turn.Errors)}");
    }
}
