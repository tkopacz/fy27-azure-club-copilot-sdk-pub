using AzureClub.Credit.Domain;

namespace AzureClub.Credit.Agent;

/// <summary>
/// Usługi danych agenta kredytowego: dokumenty wniosków, polityka, BIK (usługa testowa z licznikiem wywołań),
/// rejestr zgód klienta i decyzje analityka zapisane dla wniosku.
/// </summary>
public sealed class CreditServices
{
    /// <param name="creditDirectory">Katalog <c>dane/kredyt</c> (wnioski, <c>bik.json</c>, <c>polityka.json</c>, <c>zgody.json</c>).</param>
    /// <param name="consentsPath">Plik zgód (np. kopia robocza w <c>out/</c>); null = <c>zgody.json</c> z katalogu danych.</param>
    /// <param name="resetConsents">true = przed użyciem nadpisuje <paramref name="consentsPath"/> stanem początkowym z <c>zgody.json</c> (start bez zgody).</param>
    public CreditServices(string creditDirectory, string? consentsPath = null, bool resetConsents = false)
    {
        CreditDirectory = creditDirectory;
        Documents = new Documents(creditDirectory);
        var policyFile = Path.Combine(creditDirectory, "polityka.json");
        Policy = File.Exists(policyFile) ? CreditPolicy.Load(policyFile) : CreditPolicy.Default;
        Bik = new BikService(Path.Combine(creditDirectory, "bik.json"));
        var consentPattern = Path.Combine(creditDirectory, "zgody.json");
        Consents = consentsPath is not null && resetConsents
            ? CustomerConsents.WithReset(consentPattern, consentsPath)
            : new CustomerConsents(consentsPath ?? consentPattern);
    }

    public string CreditDirectory { get; }

    public Documents Documents { get; }

    public CreditPolicy Policy { get; }

    /// <summary>Usługa BIK z licznikiem <see cref="BikService.CallCount"/> (wspólna dla sesji tego obiektu).</summary>
    public BikService Bik { get; }

    public CustomerConsents Consents { get; }

    public AnalystDecisions Decisions(string applicationId) => AnalystDecisions.Load(CreditDirectory, applicationId);
}
