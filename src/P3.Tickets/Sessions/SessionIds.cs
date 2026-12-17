using System.Text.RegularExpressions;

namespace AzureClub.Tickets.Sessions;

/// <summary>Identyfikator sesji <c>{tenant}-{userId}-{guid}</c>: prefiks pozwala zbudować ścieżkę blobów z tenantem bez odpytywania bazy.</summary>
public static partial class SessionIds
{
    [GeneratedRegex("^[a-z0-9]+$")]
    private static partial Regex Segment();

    [GeneratedRegex("^([a-z0-9]+)-([a-z0-9]+)-[0-9a-f]{32}$")]
    private static partial Regex Full();

    public static string Create(string tenant, string userId)
    {
        if (!Segment().IsMatch(tenant ?? "")) throw new ArgumentException("Tenant: dozwolone tylko małe litery i cyfry.", nameof(tenant));
        if (!Segment().IsMatch(userId ?? "")) throw new ArgumentException("Użytkownik: dozwolone tylko małe litery i cyfry.", nameof(userId));
        return $"{tenant}-{userId}-{Guid.NewGuid():N}";
    }

    public static (string Tenant, string UserId)? Parse(string? id)
    {
        var match = Full().Match(id ?? "");
        return match.Success ? (match.Groups[1].Value, match.Groups[2].Value) : null;
    }
}
