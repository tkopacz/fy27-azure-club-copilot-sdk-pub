namespace AzureClub.P4.Factory;

/// <summary>
/// Obowiązkowe źródło pakietów workerów: to samo proxy pakietów co na hoście (NuGet.Config: <c>azure-default</c>), bez api.nuget.org.
/// Łańcuch pobrania przechodzi przez trzy hosty: indeks feedu → Azure Artifacts (<c>*.pkgs.visualstudio.com</c>) → blob z paczką
/// (<c>*.vsblob.vsassets.io</c>). Te same hosty są w allow-liście squida (<c>infra/p4/proxy/allowed-domains.txt</c>, z kropką zamiast <c>*.</c>)
/// i w <c>src/P4.Worker/NuGet.Config</c>; spójność pilnuje test.
/// </summary>
public static class PackageSource
{
    public const string NuGetIndex = "https://packagefeedproxy.microsoft.io/nuget/v3/index.json";

    /// <summary>Publiczny feed, który ma być zablokowany: dowód, że proxy pakietów jest jedyną drogą.</summary>
    public const string NuGetOrg = "https://api.nuget.org/v3/index.json";

    /// <summary>Hosty łańcucha feedu w notacji piaskownicy Copilota (<c>*.domena</c> = ścisłe poddomeny).</summary>
    public static IReadOnlyList<string> Hosts { get; } = ["packagefeedproxy.microsoft.io", "*.pkgs.visualstudio.com", "*.vsblob.vsassets.io"];

    public static string FeedHost => new Uri(NuGetIndex).Host;
}
