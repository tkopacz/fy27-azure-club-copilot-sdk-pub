using System.Security.Cryptography;
using AzureClub.Shared;
using Microsoft.Copilot;
using Microsoft.Copilot.Rpc;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AzureClub.Tickets.Ahp;

/// <summary>
/// Host AHP (eksperymentalny w SDK 2.0.10) dla konsultanta L2: uwierzytelnienie tokenem, sesje tworzone i wznawiane przez klienta AHP
/// dostają prompt konsultanta, narzędzia z <c>add_note</c> i domyślną odmowę uprawnień (<see cref="AhpSessionConfiguration"/>).
/// Używa osobnego klienta bez sessionFs: w SDK 2.0.10 sesje z sessionFs nie dają się opublikować ani zmaterializować przez AHP.
/// </summary>
public sealed class AhpServer(
    P3Options options, AppOptions appOptions, AhpSessionConfiguration configuration, AhpAuthentication authentication,
    ILogger<AhpServer> log) : IHostedService, IAsyncDisposable
{
    private CopilotClient? _client;
    private AhpHost? _host;

    public string? Url => _host?.Url;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        RuntimeEnvironment.PrepareInProcessRuntime();
        var directory = Path.Combine(appOptions.Model.DataDirectory ?? CopilotFactory.DefaultDataDirectory(), "ahp");
        Directory.CreateDirectory(directory);

        _client = new CopilotClient(new CopilotClientOptions
        {
            Mode = CopilotClientMode.Empty,
            Runtime = RuntimeConnection.ForInProcess(directory, options.IdleSeconds),
            Observability = new ClientObservabilityOptions { Logger = log },
        });

        try
        {
            await _client.StartAsync(cancellationToken);
            _host = await _client.StartAhpHostAsync(new AhpHostOptions
            {
                Authentication = new AhpHostAuthentication.Custom(AhpAuthentication.ConsultantIdentity,
                    (token, ct) => authentication.VerifyAsync(token, ct)!),
                LocalServer = new HostLocalServerOptions { Port = options.Ahp.Port, Token = options.Ahp.ConnectionToken },
                AllowCreatingNewSessions = true,
                CreateSession = async request =>
                {
                    configuration.ConfigureCreate(request.Config, request.Authentication);
                    var session = await _client.CreateSessionAsync(request.Config, request.CancellationToken);
                    log.LogInformation("AHP: konsultant {Tozsamosc} utworzył sesję {SessionId}.", IdentityOf(request.Authentication), session.SessionId);
                    return session;
                },
                ResumeSession = async request =>
                {
                    configuration.ConfigureResume(request.Config, request.Authentication);
                    log.LogInformation("AHP: konsultant {Tozsamosc} wznawia sesję {SessionId}.", IdentityOf(request.Authentication), request.SessionId);
                    return await _client.ResumeSessionAsync(request.SessionId, request.Config, request.CancellationToken);
                },
            }, cancellationToken);
        }
        catch
        {
            var client = _client;
            _client = null;
            if (client is not null)
            {
                try { await client.StopAsync(); }
                finally { await client.DisposeAsync(); }
            }

            throw;
        }

        log.LogInformation("Host AHP nasłuchuje pod {Url} (tożsamość konsultanta: {Tozsamosc}).", _host.Url, AhpAuthentication.ConsultantIdentity);
        // Tokeny trafiają tylko na stderr procesu (nie do ILogger i jego dostawców), a gdy są ustawione w konfiguracji, nie są wypisywane wcale.
        if (options.Ahp.TokensGenerated)
            Console.Error.WriteLine($"Tokeny AHP wylosowane na czas działania (tylko lokalnie): połączenie={options.Ahp.ConnectionToken} konsultant={options.Ahp.Token}");
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_client is not null) await _client.StopAsync();
    }

    public async ValueTask DisposeAsync()
    {
        if (_client is not null) await _client.DisposeAsync();
    }

    private static string IdentityOf(Microsoft.Copilot.Rpc.HostSessionAuthentication authentication) =>
        authentication is Microsoft.Copilot.Rpc.HostSessionAuthenticationCustom { Identity: { } t } ? t : "nieznana";

    public static string RandomToken() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
}
