namespace AzureClub.P4.Factory;

public sealed record ProbeResult(bool Ok, string Description);

/// <summary>
/// Sonda sieci wykonywana przez host (<c>podman exec w-&lt;id&gt; curl</c>), nie przez agenta: example.com i api.nuget.org muszą być
/// zablokowane przez proxy, a obowiązkowy feed pakietów (<see cref="PackageSource"/>) osiągalny przez proxy z allow-listą.
/// </summary>
public static class NetworkProbe
{
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(30);

    public static async Task<ProbeResult> RunAsync(IPodman podman, string container, CancellationToken ct = default)
    {
        var blocked = await Curl(podman, container, 5, "https://example.com", ct);
        var nugetOrg = await Curl(podman, container, 5, PackageSource.NuGetOrg, ct);
        var feed = await Curl(podman, container, 10, PackageSource.NuGetIndex, ct);
        var feedHost = PackageSource.FeedHost;

        var reasons = new List<string>();
        if (IsReachable(blocked))
            reasons.Add("example.com jest osiągalne (kod 200): sieć workera nie jest ograniczona");
        if (IsReachable(nugetOrg))
            reasons.Add("api.nuget.org jest osiągalne (kod 200): proxy pakietów da się ominąć");
        if (!IsReachable(feed))
            reasons.Add($"{feedHost} niedostępne przez proxy (kod {ExitCode(feed)}): {Masking.Mask(feed.Errors).Trim()}");

        if (reasons.Count > 0)
            return new ProbeResult(false, string.Join("; ", reasons));

        return new ProbeResult(true,
            $"example.com zablokowane ({Reason(blocked)}), api.nuget.org zablokowane ({Reason(nugetOrg)}), {feedHost}: 200 przez proxy");
    }

    private static bool IsReachable(CommandResult result) => result.Ok && result.Output.Trim() == "200";

    private static string Reason(CommandResult result) =>
        result.Errors.Contains("403", StringComparison.Ordinal) ? "odmowa proxy 403" : $"curl zakończył się kodem {result.ExitCode}";

    private static Task<CommandResult> Curl(IPodman podman, string container, int timeoutSeconds, string address, CancellationToken ct) =>
        podman.RunAsync(["exec", container, "curl", "-sS", "-m", timeoutSeconds.ToString(), "-o", "/dev/null", "-w", "%{http_code}", address], CommandTimeout, ct);

    private static string ExitCode(CommandResult result) => result.Ok ? result.Output.Trim() : $"curl {result.ExitCode}";
}
