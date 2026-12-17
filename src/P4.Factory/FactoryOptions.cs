using Microsoft.Extensions.Configuration;

namespace AzureClub.P4.Factory;

/// <summary>Ustawienia fabryki (sekcja „Fabryka” w appsettings.json).</summary>
public sealed class FactoryOptions
{
    public const string SectionName = "Fabryka";

    /// <summary>Usługi, którym wolno przydzielić workera (katalog <c>services/&lt;usluga&gt;</c>).</summary>
    [ConfigurationKeyName("Uslugi")]
    public string[] Services { get; set; } = ["catalog", "cart", "orders", "payments"];

    [ConfigurationKeyName("MaksWorkerow")]
    public int MaxWorkers { get; set; } = 4;

    /// <summary>Ile razy host może wznowić workera po nieudanej bramce (z uwagami bramki), zanim zadanie uzna za nieudane.</summary>
    [ConfigurationKeyName("MaksPoprawek")]
    public int MaxRevisions { get; set; } = 2;

    /// <summary>Brak jakichkolwiek zdarzeń sesji przez ten czas → <c>AbortAsync</c> i stan „zawieszony”.</summary>
    [ConfigurationKeyName("BrakZdarzen")]
    public TimeSpan NoEventsTimeout { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>Twardy limit jednej tury workera, niezależny od nadzoru ciszy (model mógłby „pracować” w nieskończoność).</summary>
    [ConfigurationKeyName("LimitTuryWorkera")]
    public TimeSpan WorkerTurnLimit { get; set; } = TimeSpan.FromMinutes(30);

    [ConfigurationKeyName("OkresNadzoru")]
    public TimeSpan SupervisionPeriod { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Budżet AI Credits na jedną sesję workera (<c>execution.limits</c>).</summary>
    [ConfigurationKeyName("BudzetWorkeraAiCredits")]
    public double? WorkerBudgetAiCredits { get; set; } = 50;

    [ConfigurationKeyName("PortOd")]
    public int PortFrom { get; set; } = 4321;

    [ConfigurationKeyName("PortDo")]
    public int PortTo { get; set; } = 4330;

    [ConfigurationKeyName("ObrazWorkera")]
    public string WorkerImage { get; set; } = "contoso/copilot-worker";

    [ConfigurationKeyName("ObrazProxy")]
    public string ProxyImage { get; set; } = "contoso/fabryka-proxy";

    [ConfigurationKeyName("Siec")]
    public string Network { get; set; } = "fabryka-net";

    [ConfigurationKeyName("KontenerProxy")]
    public string ProxyContainer { get; set; } = "p4-proxy";

    [ConfigurationKeyName("PortProxy")]
    public int ProxyPort { get; set; } = 3128;

    /// <summary>Górny limit diffu przekazywanego recenzentowi (znaki); dalsza część jest obcinana z adnotacją.</summary>
    [ConfigurationKeyName("MaksDiffZnakow")]
    public int MaxDiffChars { get; set; } = 60_000;

    /// <summary>Maksymalny czas oczekiwania w <c>get_worker</c> (długie odpytywanie), żeby model nie zużywał tur na pętlę.</summary>
    [ConfigurationKeyName("MaksCzekanieSekundy")]
    public int MaxWaitSeconds { get; set; } = 90;

    /// <summary>Repozytorium chmurowe (backend „chmura”): <c>owner/nazwa</c> i gałąź bazowa.</summary>
    [ConfigurationKeyName("RepozytoriumChmury")]
    public string? CloudRepository { get; set; }

    [ConfigurationKeyName("GalazChmury")]
    public string CloudBranch { get; set; } = "main";
}
