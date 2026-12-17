using System.Diagnostics;
using AzureClub.Credit.Agent;
using AzureClub.Shared;

namespace AzureClub.P5.CreditProcess.Tests;

/// <summary>Cały proces w pamięci na prawdziwym modelu Copilot (kroki agentowe: analiza dokumentów, operat, pisarze).</summary>
[Trait("Category", "Integracja")]
public class CreditProcessIntegrationTests
{
    [Fact]
    public async Task Process_from_application_to_contract_on_real_model()
    {
        var root = Path.Combine(Path.GetTempPath(), "p5-integracja-" + Guid.NewGuid().ToString("N"));
        var spans = new System.Collections.Concurrent.ConcurrentBag<Activity>();
        using var listener = new ActivityListener { ShouldListenTo = z => z.Name == Telemetry.SourceName, Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded, ActivityStopped = spans.Add };
        ActivitySource.AddActivityListener(listener);
        try
        {
            var services = new CreditServices(Repo.Data("kredyt"), Path.Combine(root, "zgody.json"), resetConsents: true);
            var store = new ProcessStore(Path.Combine(root, "out"));
            using var audit = new Audit(Path.Combine(root, "audyt.jsonl"));
            await using var factory = new CopilotFactory(new AppOptions { Limits = { TurnTimeoutSeconds = 120 } });
            var context = new ProcessContext(services, store, new CopilotSteps(factory, services, store, audit));

            var run = await InProcessRunner.RunAsync(CreditWorkflow.Build(context), new ApplicationReceived("W-2026-0412", true),
                (z, _) => Task.FromResult<object>(z.PortInfo.PortId == Ports.Acceptance
                    ? new Acceptance("W-2026-0412", true, "analityk-1")
                    : new Decision("W-2026-0412", DecisionKind.YesDifferentAmount, 250_000m, "komitet-1", "tak, 250 000 zł")));

            run.Error.ShouldBeNull();
            run.Requests.ShouldBe([Ports.Committee, Ports.Acceptance]);
            var history = string.Join("\n", store.ReadHistory("W-2026-0412").Select(w => $"{w.Step}: {w.Description}"));
            run.Result!.Outcome.ShouldBe("umowa-wyslana", history);
            history.ShouldContain("LTV 75.0%");
            history.ShouldContain("DTI 51.4%");
            history.ShouldContain("DTI 39.5%");
            history.ShouldContain("LTV 44.6%");
            store.SessionCount("W-2026-0412", "AnalizaDokumentow").ShouldBe(1);
            store.SessionCount("W-2026-0412", "Operat").ShouldBe(1);
            File.Exists(Path.Combine(store.DirectoryFor("W-2026-0412"), "umowa.md")).ShouldBeTrue();

            var all = spans.ToDictionary(s => s.Id!);
            spans.Where(s => s.OperationName.StartsWith("persona.", StringComparison.Ordinal) || s.OperationName.StartsWith("narzedzie.", StringComparison.Ordinal))
                .ShouldContain(s => InStep(s, "krok.AnalizaDokumentow", all));
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }

    // Spany hooków mają rodzica ustawionego jawnie (ParentId), więc łańcuch śledzimy po identyfikatorach.
    private static bool InStep(Activity span, string step, IReadOnlyDictionary<string, Activity> all)
    {
        for (var id = span.ParentId; id is not null && all.TryGetValue(id, out var parent); id = parent.ParentId)
            if (parent.OperationName == step)
                return true;
        return false;
    }
}
