using AzureClub.Credit.Domain;
using Microsoft.Agents.AI.Workflows;

namespace AzureClub.P5.CreditProcess;

public static class CreditWorkflow
{
    public const string Name = "KredytOdWnioskuDoUmowy";

    /// <summary>
    /// Przyjęcie → [AnalizaDokumentow ‖ Operat ‖ Bik] → Scoring (fan-in) → analityk albo komitet (RequestPort) → Rozstrzygniecie →
    /// ProjektUmowy albo PismoOdmowne → Akceptacja (RequestPort) → Wysyłka. Ten sam graf działa w pamięci (z checkpointami) i na Durable Task.
    /// </summary>
    public static Workflow Build(ProcessContext k)
    {
        var policy = k.Policy;
        var intake = new IntakeExecutor(k);
        var analysis = new DocumentAnalysisExecutor(k);
        var appraisal = new AppraisalExecutor(k);
        var bik = new BikExecutor(k);
        var scoring = new ScoringExecutor(k);
        var analystDecision = RequestPort.Create<CreditAssessment, Decision>(Ports.AnalystDecision);
        var committee = RequestPort.Create<CreditAssessment, Decision>(Ports.Committee);
        var resolution = new ResolutionExecutor(k);
        var draftContract = new DraftContractExecutor(k);
        var rejectionLetter = new RejectionLetterExecutor(k);
        var acceptance = RequestPort.Create<Document, Acceptance>(Ports.Acceptance);
        var dispatch = new DispatchExecutor(k);

        return new WorkflowBuilder(intake)
            .WithName(Name)
            .AddFanOutEdge(intake, [analysis, appraisal, bik])
            .AddFanInBarrierEdge([analysis, appraisal, bik], scoring)
            .AddEdge<CreditAssessment>(scoring, analystDecision, o => o is not null && o.AnalystDecides(policy))
            .AddEdge<CreditAssessment>(scoring, committee, o => o is not null && !o.AnalystDecides(policy))
            .AddEdge(analystDecision, resolution)
            .AddEdge(committee, resolution)
            .AddEdge<Resolution>(resolution, draftContract, r => r is not null && GrantsCredit(r))
            .AddEdge<Resolution>(resolution, rejectionLetter, r => r is not null && !GrantsCredit(r))
            .AddEdge(draftContract, acceptance)
            .AddEdge(rejectionLetter, acceptance)
            .AddEdge(acceptance, dispatch)
            .WithOutputFrom(dispatch)
            .Build();
    }

    /// <summary>„Tak” przyznaje kredyt zawsze (wyjątek komitetu); „inna kwota” tylko, gdy ponowny scoring mieści się w polityce; „nie” nigdy.</summary>
    public static bool GrantsCredit(Resolution r) => r.Decision.Kind switch
    {
        DecisionKind.Yes => true,
        DecisionKind.YesDifferentAmount => r.Assessment.Scoring.WithinPolicy,
        _ => false,
    };
}
