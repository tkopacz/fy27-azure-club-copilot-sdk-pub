using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace AzureClub.P4.Factory;

/// <summary>Sekrety (token GitHub, token połączenia z runtime) nigdy nie trafiają do logów ani widoku: zarejestrowane wartości i wzorce tokenów GitHub są maskowane.</summary>
public static partial class Masking
{
    private const int MinimumLength = 8;
    private static readonly ConcurrentDictionary<string, byte> Secrets = new();

    public static void Register(string? secret)
    {
        if (!string.IsNullOrWhiteSpace(secret) && secret.Length >= MinimumLength)
            Secrets[secret] = 0;
    }

    public static string Mask(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return "";
        foreach (var secret in Secrets.Keys)
            text = text.Replace(secret, "***", StringComparison.Ordinal);
        return GitHubTokenPattern().Replace(text, "***");
    }

    [GeneratedRegex(@"\b(?:gh[opsur]_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,})")]
    private static partial Regex GitHubTokenPattern();
}
