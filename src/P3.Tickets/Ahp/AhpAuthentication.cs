using System.Security.Cryptography;
using System.Text;
using Microsoft.Copilot;

namespace AzureClub.Tickets.Ahp;

/// <summary>
/// Weryfikacja tokenu połączenia z hostem AHP. Tożsamość jest stała (wspólny sekret grupy konsultantów L2);
/// token pochodzi tylko z konfiguracji lokalnej (<c>Ahp:Token</c>), nigdy z repozytorium.
/// </summary>
public sealed class AhpAuthentication
{
    public const string ConsultantIdentity = "konsultant-l2";

    private readonly byte[] _expectedHash;
    private readonly TimeSpan _validity;
    private readonly TimeProvider _timeProvider;

    public AhpAuthentication(string token, TimeSpan validity, TimeProvider timeProvider)
    {
        if (string.IsNullOrWhiteSpace(token))
            throw new InvalidOperationException("Brak tokenu AHP (Ahp:Token): host AHP nie zostanie uruchomiony bez uwierzytelniania.");
        _expectedHash = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        _validity = validity;
        _timeProvider = timeProvider;
    }

    public Task<AhpAuthenticationResult?> VerifyAsync(string token, CancellationToken ct)
    {
        var provided = SHA256.HashData(Encoding.UTF8.GetBytes(token ?? ""));
        if (!CryptographicOperations.FixedTimeEquals(provided, _expectedHash))
            return Task.FromResult<AhpAuthenticationResult?>(null);

        var expiresAt = _timeProvider.GetUtcNow().Add(_validity).ToString("O");
        return Task.FromResult<AhpAuthenticationResult?>(new AhpAuthenticationResult(ConsultantIdentity, expiresAt));
    }
}
