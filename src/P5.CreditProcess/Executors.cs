using System.Diagnostics;
using System.Globalization;
using AzureClub.Credit.Agent;
using AzureClub.Credit.Domain;
using AzureClub.Shared;
using Microsoft.Agents.AI.Workflows;

namespace AzureClub.P5.CreditProcess;

/// <summary>Zależności kroków workflow: usługi kredytowe, magazyn plików procesu i kroki z modelem.</summary>
public sealed class ProcessContext(CreditServices services, ProcessStore store, IAgentSteps steps)
{
    public CreditServices Services { get; } = services;

    public ProcessStore Store { get; } = store;

    public IAgentSteps Steps { get; } = steps;

    public CreditPolicy Policy => Services.Policy;

    /// <summary>Span kroku: spany tur Copilot z <see cref="CreditAgent"/> i własnych sesji zagnieżdżają się w nim.</summary>
    public Activity? Span(string step, string applicationId)
    {
        var span = Telemetry.Source.StartActivity($"krok.{step}", ActivityKind.Internal);
        span?.SetTag("proces.krok", step);
        span?.SetTag("proces.wniosek", applicationId);
        return span;
    }
}

public sealed class IntakeExecutor(ProcessContext k) : Executor<ApplicationReceived, ApplicationComplete>("Przyjecie")
{
    public override ValueTask<ApplicationComplete> HandleAsync(ApplicationReceived message, IWorkflowContext context, CancellationToken cancellationToken = default)
    {
        using var span = k.Span("Przyjecie", message.ApplicationId);
        var application = k.Services.Documents.Application(message.ApplicationId);
        var documents = k.Services.Documents.List(message.ApplicationId);
        var missing = application.Documents.Where(d => documents.All(x => x.Id != d.Id)).Select(d => d.Id).ToList();
        if (missing.Count > 0)
            throw new InvalidOperationException($"Wniosek {message.ApplicationId} jest niekompletny, brakuje dokumentów: {string.Join(", ", missing)}.");

        if (message.BikConsent && !k.Services.Consents.HasBikConsent(message.ApplicationId))
            k.Services.Consents.RegisterBik(message.ApplicationId);

        var decisions = k.Services.Decisions(message.ApplicationId);
        k.Store.ClearBranches(message.ApplicationId);
        k.Store.History(message.ApplicationId, "Przyjecie",
            $"wniosek kompletny ({application.Documents.Count} dokumentów); zgoda BIK: {(k.Services.Consents.HasBikConsent(message.ApplicationId) ? "tak" : "nie")}; zapisane decyzje analityka: {decisions.Answer(QuestionCodes.BusinessUnder12M) ?? "brak"}");
        return ValueTask.FromResult(new ApplicationComplete(message.ApplicationId));
    }
}

public sealed class DocumentAnalysisExecutor(ProcessContext k) : Executor<ApplicationComplete, BranchResult>("AnalizaDokumentow")
{
    public override async ValueTask<BranchResult> HandleAsync(ApplicationComplete message, IWorkflowContext context, CancellationToken cancellationToken = default)
    {
        using var span = k.Span("AnalizaDokumentow", message.ApplicationId);
        var analysis = await k.Steps.AnalyzeDocumentsAsync(message.ApplicationId, cancellationToken);
        k.Store.History(message.ApplicationId, "AnalizaDokumentow",
            $"fakty: {analysis.Facts.Count}, dochody: {analysis.Incomes.Count}, zobowiązania: {analysis.Liabilities.Count}, pytania otwarte: {analysis.OpenQuestions.Count}");
        return new BranchResult(message.ApplicationId, "analiza", analysis, null, null);
    }
}

public sealed class AppraisalExecutor(ProcessContext k) : Executor<ApplicationComplete, BranchResult>("Operat")
{
    public override async ValueTask<BranchResult> HandleAsync(ApplicationComplete message, IWorkflowContext context, CancellationToken cancellationToken = default)
    {
        using var span = k.Span("Operat", message.ApplicationId);
        var reading = await k.Steps.ReadAppraisalAsync(message.ApplicationId, cancellationToken);
        var application = k.Services.Documents.Application(message.ApplicationId);
        var ltv = Scoring.Ltv(application.Amount, reading.MarketValue);
        k.Store.History(message.ApplicationId, "Operat",
            $"wartość rynkowa {Pln(reading.MarketValue)} ({reading.Source.DocId} s. {reading.Source.Page}); LTV {ltv.ToString("0.0", CultureInfo.InvariantCulture)}% (liczy kod)");
        return new BranchResult(message.ApplicationId, "operat", null, reading, null);
    }

    internal static string Pln(decimal amount) => amount.ToString("N0", CultureInfo.GetCultureInfo("pl-PL")) + " zł";
}

public sealed class BikExecutor(ProcessContext k) : Executor<ApplicationComplete, BranchResult>("Bik")
{
    public override ValueTask<BranchResult> HandleAsync(ApplicationComplete message, IWorkflowContext context, CancellationToken cancellationToken = default)
    {
        using var span = k.Span("Bik", message.ApplicationId);
        if (!k.Services.Consents.HasBikConsent(message.ApplicationId))
        {
            k.Store.History(message.ApplicationId, "Bik", "brak zgody klienta na BIK: raport nie został pobrany, scoring bez pozycji z BIK");
            return ValueTask.FromResult(new BranchResult(message.ApplicationId, "bik", null, null, []));
        }

        var entries = k.Services.Bik.Report(message.ApplicationId);
        k.Store.History(message.ApplicationId, "Bik", $"raport BIK: {entries.Count} pozycji");
        return ValueTask.FromResult(new BranchResult(message.ApplicationId, "bik", null, null, entries));
    }
}

/// <summary>
/// Fan-in trzech gałęzi. Durable Task dostarcza tablicę wyników naraz, a wykonanie w pamięci — wyniki pojedynczo po barierze;
/// krok obsługuje oba kształty (w pamięci zbiera wyniki w magazynie i liczy po trzecim).
/// </summary>
public sealed class ScoringExecutor(ProcessContext k) : Executor<BranchResult[], CreditAssessment>("Scoring")
{
    private const int BranchCount = 3;

    protected override ProtocolBuilder ConfigureProtocol(ProtocolBuilder protocolBuilder) =>
        base.ConfigureProtocol(protocolBuilder)
            .ConfigureRoutes(r => r.AddHandler<BranchResult>(CollectAsync))
            .SendsMessage<CreditAssessment>();

    public override ValueTask<CreditAssessment> HandleAsync(BranchResult[] message, IWorkflowContext context, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(Calculate(message));

    private async ValueTask CollectAsync(BranchResult result, IWorkflowContext context, CancellationToken cancellationToken)
    {
        var collected = k.Store.AddBranch(result.ApplicationId, result);
        if (collected.Count == BranchCount)
            await context.SendMessageAsync(Calculate(collected.ToArray()), cancellationToken: cancellationToken);
    }

    private CreditAssessment Calculate(BranchResult[] message)
    {
        var applicationId = message.Select(m => m.ApplicationId).Distinct().Single();
        using var span = k.Span("Scoring", applicationId);
        var analysis = message.Select(m => m.Analysis).OfType<AnalysisResult>().Single();
        var appraisal = message.Select(m => m.Appraisal).OfType<AppraisalReading>().Single();
        var bik = message.Select(m => m.Bik).OfType<IReadOnlyList<BikEntry>>().Single();

        var application = k.Services.Documents.Application(applicationId);
        var basis = ScoreCalculator.Build(application, analysis, appraisal, bik, k.Services.Decisions(applicationId));
        k.Store.SaveBasis(applicationId, basis);
        var assessment = ScoreCalculator.Assess(basis, k.Policy);
        k.Store.History(applicationId, "Scoring", Describe(assessment, k.Policy));
        return assessment;
    }
    internal static string Describe(CreditAssessment o, CreditPolicy p) =>
        $"kwota {AppraisalExecutor.Pln(o.Scoring.Amount)}; rata {o.Scoring.Installment.ToString("N2", CultureInfo.GetCultureInfo("pl-PL"))} zł; DTI {o.Scoring.Dti.ToString("0.0", CultureInfo.InvariantCulture)}% (limit {o.Scoring.DtiLimit.ToString("0.0", CultureInfo.InvariantCulture)}%); LTV {o.Ltv.ToString("0.0", CultureInfo.InvariantCulture)}% (limit {p.LtvLimitPercent}%); w polityce: {(o.Scoring.WithinPolicy ? "tak" : "nie")}; decyduje: {(o.AnalystDecides(p) ? "analityk" : "komitet")}";
}

/// <summary>Zapisuje decyzję człowieka i — przy „innej kwocie” — ponownie liczy scoring (kodem, na zapisanej podstawie).</summary>
public sealed class ResolutionExecutor(ProcessContext k) : Executor<Decision, Resolution>("Rozstrzygniecie")
{
    public override ValueTask<Resolution> HandleAsync(Decision message, IWorkflowContext context, CancellationToken cancellationToken = default)
    {
        using var span = k.Span("Rozstrzygniecie", message.ApplicationId);
        if (string.IsNullOrWhiteSpace(message.Author) || string.IsNullOrWhiteSpace(message.Justification))
            throw new InvalidOperationException("Decyzja wymaga autora i uzasadnienia.");
        if (message.Kind == DecisionKind.YesDifferentAmount && message.Amount is not > 0)
            throw new InvalidOperationException("Decyzja „tak, inna kwota” wymaga kwoty większej od zera.");

        var basis = k.Store.ReadBasis(message.ApplicationId);
        var original = ScoreCalculator.Assess(basis, k.Policy);
        var authority = original.AnalystDecides(k.Policy) ? "analityk" : "komitet";
        var saved = k.Store.SaveDecision(message);

        var assessment = message.Kind == DecisionKind.YesDifferentAmount ? ScoreCalculator.Assess(basis, k.Policy, message.Amount) : original;
        if (message.Kind == DecisionKind.YesDifferentAmount)
            k.Store.History(message.ApplicationId, "Scoring", "ponowny scoring po decyzji: " + ScoringExecutor.Describe(assessment, k.Policy));
        return ValueTask.FromResult(new Resolution(message.ApplicationId, saved, assessment, authority));
    }
}

public sealed class DraftContractExecutor(ProcessContext k) : Executor<Resolution, Document>("ProjektUmowy")
{
    public override async ValueTask<Document> HandleAsync(Resolution message, IWorkflowContext context, CancellationToken cancellationToken = default)
    {
        using var span = k.Span("ProjektUmowy", message.ApplicationId);
        var application = k.Services.Documents.Application(message.ApplicationId);
        var o = message.Assessment;
        var circumstances = new List<string> { "Kredyt zabezpieczony hipoteką na nabywanym lokalu mieszkalnym." };
        if (message.Decision.Kind == DecisionKind.YesDifferentAmount)
            circumstances.Add("Kwota kredytu jest niższa niż wnioskowana na mocy decyzji organu decyzyjnego.");

        var terms = await k.Steps.WriteSpecialTermsAsync(new LetterContext(message.ApplicationId, application.Purpose, circumstances), cancellationToken);
        var pl = CultureInfo.GetCultureInfo("pl-PL");
        var content = $"""
            # Projekt umowy kredytu hipotecznego

            Bank: Contoso Bank S.A.
            Wniosek: {application.Id}
            Kredytobiorca: {application.Customer}
            Cel kredytu: {application.Purpose}

            ## Parametry kredytu (z systemu, nie z modelu)

            - Kwota kredytu: {AppraisalExecutor.Pln(o.Scoring.Amount)}
            - Okres kredytowania: {application.TermMonths} miesięcy
            - Oprocentowanie ({application.InterestRateType}): {application.InterestRate.ToString("0.0#", pl)}% w skali roku
            - Rata miesięczna: {o.Scoring.Installment.ToString("N2", pl)} zł
            - DTI po udzieleniu kredytu: {o.Scoring.Dti.ToString("0.0", pl)}%
            - LTV: {o.Ltv.ToString("0.0", pl)}% (wartość zabezpieczenia {AppraisalExecutor.Pln(o.PropertyValue)})
            - Decyzja: {DecisionKindNames.Of(message.Decision.Kind)}; autor: {message.Decision.Author} ({message.Authority}); uzasadnienie: {message.Decision.Justification}

            ## Warunki szczególne

            {terms}
            """;
        var document = new Document(message.ApplicationId, DocumentKinds.Contract, content);
        k.Store.SaveDocument(message.ApplicationId, document);
        k.Store.History(message.ApplicationId, "ProjektUmowy", "projekt umowy przygotowany do akceptacji");
        return document;
    }
}

public sealed class RejectionLetterExecutor(ProcessContext k) : Executor<Resolution, Document>("PismoOdmowne")
{
    public override async ValueTask<Document> HandleAsync(Resolution message, IWorkflowContext context, CancellationToken cancellationToken = default)
    {
        using var span = k.Span("PismoOdmowne", message.ApplicationId);
        var application = k.Services.Documents.Application(message.ApplicationId);
        var o = message.Assessment;
        var p = k.Policy;
        var reasons = new List<string>();
        if (message.Decision.Kind == DecisionKind.No)
            reasons.Add($"Organ decyzyjny ({message.Authority}) odmówił udzielenia kredytu.");
        if (o.Scoring.Dti > p.DtiLimitPercent)
            reasons.Add("Wskaźnik obciążenia dochodu ratami przekracza limit polityki kredytowej.");
        if (o.Ltv > p.LtvLimitPercent)
            reasons.Add("Wskaźnik wartości kredytu do wartości zabezpieczenia przekracza limit polityki kredytowej.");
        if (reasons.Count == 0)
            reasons.Add("Warunki polityki kredytowej nie zostały spełnione.");

        var justification = await k.Steps.WriteRejectionReasonAsync(new LetterContext(message.ApplicationId, application.Purpose, reasons), cancellationToken);
        var pl = CultureInfo.GetCultureInfo("pl-PL");
        var content = $"""
            # Pismo odmowne

            Contoso Bank S.A.
            Wniosek: {application.Id}
            Adresat: {application.Customer}

            Informujemy, że wniosek o kredyt hipoteczny na kwotę {AppraisalExecutor.Pln(o.RequestedAmount)} nie został uwzględniony.

            ## Wskaźniki (z systemu, nie z modelu)

            - DTI: {o.Scoring.Dti.ToString("0.0", pl)}% (limit {o.Scoring.DtiLimit.ToString("0.0", pl)}%)
            - LTV: {o.Ltv.ToString("0.0", pl)}% (limit {p.LtvLimitPercent.ToString("0.0", pl)}%)
            - Największa kwota mieszcząca się w limicie DTI: {AppraisalExecutor.Pln(o.Scoring.MaxAmount)}
            - Decyzja: {DecisionKindNames.Of(message.Decision.Kind)}; autor: {message.Decision.Author} ({message.Authority})

            ## Uzasadnienie

            {justification}
            """;
        var document = new Document(message.ApplicationId, DocumentKinds.RejectionLetter, content);
        k.Store.SaveDocument(message.ApplicationId, document);
        k.Store.History(message.ApplicationId, "PismoOdmowne", "pismo odmowne przygotowane do akceptacji");
        return document;
    }
}

[YieldsOutput(typeof(ProcessResult))]
public sealed class DispatchExecutor(ProcessContext k) : Executor<Acceptance, ProcessResult>("Wysylka")
{
    public override async ValueTask<ProcessResult> HandleAsync(Acceptance message, IWorkflowContext context, CancellationToken cancellationToken = default)
    {
        using var span = k.Span("Wysylka", message.ApplicationId);
        var document = k.Store.ReadDocument(message.ApplicationId);
        var directory = k.Store.DirectoryFor(message.ApplicationId);
        var files = new List<string>();
        string outcome;

        k.Store.History(message.ApplicationId, "Akceptacja",
            $"{(message.Accepted ? "zaakceptowano" : "odrzucono")} ({message.Author}){(string.IsNullOrWhiteSpace(message.Notes) ? "" : ": " + message.Notes)}");

        if (message.Accepted)
        {
            var file = document.Kind == DocumentKinds.Contract ? "umowa.md" : "pismo-odmowne.md";
            await File.WriteAllTextAsync(Path.Combine(directory, file), document.Content, cancellationToken);
            files.Add(file);
            outcome = document.Kind == DocumentKinds.Contract ? "umowa-wyslana" : "odmowa-wyslana";
        }
        else
        {
            outcome = "niewyslano";
        }

        var amount = document.Kind == DocumentKinds.Contract ? FindAmount(k.Store, message.ApplicationId) : null;
        k.Store.History(message.ApplicationId, "Wysylka", $"rezultat: {outcome}");

        var result = new ProcessResult(message.ApplicationId, outcome, amount, directory, files);
        k.Store.Save(message.ApplicationId, "wynik.json", result);
        files.Add("wynik.json");
        await context.YieldOutputAsync(result, cancellationToken);
        return result;
    }

    private static string? FindAmount(ProcessStore store, string applicationId)
    {
        var decision = store.ReadDecisions(applicationId).LastOrDefault();
        return AppraisalExecutor.Pln(decision?.Kind == DecisionKind.YesDifferentAmount ? decision.Amount ?? 0 : store.ReadBasis(applicationId).Input.Amount);
    }
}
