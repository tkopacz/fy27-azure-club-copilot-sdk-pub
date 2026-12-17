namespace AzureClub.P4.Factory;

/// <summary>Token konta zalogowanego w GitHub CLI (<c>gh auth token</c>): trafia wyłącznie do zmiennej środowiska kontenera, nigdy do pliku, obrazu ani logu.</summary>
public static class GitHubToken
{
    public static async Task<string> GetAsync(CancellationToken ct = default)
    {
        CommandResult result;
        try
        {
            // wyjście nie jest maskowane, bo jest samym tokenem; od razu po odczycie trafia do rejestru maskowania
            result = await ProcessRunner.RunAsync("gh", ["auth", "token"], TimeSpan.FromSeconds(30), ct, maskOutput: false);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            throw new InvalidOperationException("nie znaleziono GitHub CLI (gh): zainstaluj je i zaloguj się poleceniem gh auth login");
        }

        var token = result.Output.Trim();
        if (!result.Ok || string.IsNullOrWhiteSpace(token))
            throw new InvalidOperationException("gh auth token nie zwrócił tokenu: zaloguj się poleceniem gh auth login");
        Masking.Register(token);
        return token;
    }
}
