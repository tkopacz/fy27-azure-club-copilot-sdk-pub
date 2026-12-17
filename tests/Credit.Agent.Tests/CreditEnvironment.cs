using AzureClub.Shared;
using Xunit.Abstractions;

namespace AzureClub.Credit.Agent.Tests;

/// <summary>Środowisko testu z prawdziwym modelem: dane z <c>dane/kredyt</c>, robocza kopia zgód (start bez zgody) i audyt w <c>out/testy/</c>.</summary>
internal sealed class CreditEnvironment : IAsyncDisposable
{
    public const string ApplicationId = "W-2026-0412";

    public CreditEnvironment(ITestOutputHelper output, CreditAgent.Mode mode, IAnalyst? analyst = null, int turnSeconds = 240)
    {
        var directory = Repo.Out("testy", Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(directory);
        Services = new CreditServices(Repo.Data("kredyt"), Path.Combine(directory, "zgody.json"), resetConsents: true);
        Audit = new Audit(Path.Combine(directory, "audyt.jsonl"));
        Factory = new CopilotFactory(new AppOptions { Limits = { LargeOutputBytes = 2000, TurnTimeoutSeconds = turnSeconds }, Telemetry = { Enabled = false } });
        Analyst = analyst as AutomaticAnalyst;
        Agent = new CreditAgent(Factory, Services, mode, Audit, analyst,
            Path.Combine(AppContext.BaseDirectory, "prompts"));
        _output = output;
    }

    private readonly ITestOutputHelper _output;

    public CreditServices Services { get; }
    public Audit Audit { get; }
    public CopilotFactory Factory { get; }
    public AutomaticAnalyst? Analyst { get; }
    public CreditAgent Agent { get; }

    public void Print(AgentSession session)
    {
        foreach (var w in session.Log.ToolCalls)
            _output.WriteLine($"NARZEDZIE {w.ToolName} ok={w.Success} {w.ResultSize}B args={Shorten(w.Arguments)} -> {Shorten(w.Result)}");
        foreach (var w in Audit.Entries.Where(w => w.Kind is AuditEntryKind.Hook or AuditEntryKind.Persona or AuditEntryKind.Analyst or AuditEntryKind.Host))
            _output.WriteLine($"AUDYT {w.Kind} persona={w.Persona} narzedzie={w.Tool} decyzja={w.Decision} powod={w.Reason} {Shorten(w.Content)}");
    }

    private static string Shorten(string? t) => t is null ? "" : t.Length <= 220 ? t : t[..220] + "…";

    public async ValueTask DisposeAsync()
    {
        Audit.Dispose();
        await Factory.DisposeAsync();
    }
}
