using Microsoft.Data.Sqlite;

namespace AzureClub.Tickets.Storage;

public sealed record SessionOwner(string Tenant, string UserId);

/// <summary>Rejestr sesja → właściciel w SQLite: jedyne źródło prawdy dla kontroli dostępu, niezależne od runtime i od instancji.</summary>
public sealed class SessionOwners(SqliteDatabase database)
{
    public void Register(string sessionId, string tenant, string userId)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT OR IGNORE INTO WlascicieleSesji (SessionId, Tenant, UserId, Utworzono) VALUES ($s, $t, $u, $c)";
        command.Parameters.AddWithValue("$s", sessionId);
        command.Parameters.AddWithValue("$t", tenant);
        command.Parameters.AddWithValue("$u", userId);
        command.Parameters.AddWithValue("$c", SqliteDatabase.Now());
        command.ExecuteNonQuery();

        var current = Find(connection, sessionId);
        if (current != new SessionOwner(tenant, userId))
            throw new InvalidOperationException($"Sesja {sessionId} ma już innego właściciela.");
    }

    public SessionOwner? Find(string sessionId)
    {
        using var connection = database.Open();
        return Find(connection, sessionId);
    }

    public bool Delete(string sessionId)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM WlascicieleSesji WHERE SessionId = $s";
        command.Parameters.AddWithValue("$s", sessionId);
        return command.ExecuteNonQuery() > 0;
    }

    /// <summary>Wspólny znacznik „sesja jest usuwana”: widzą go wszystkie instancje, więc żadna nie wskrzesi blobów późnym zapisem runtime.</summary>
    public void MarkDeleted(string sessionId)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT OR IGNORE INTO SesjeUsuniete (SessionId, Usunieto) VALUES ($s, $c)";
        command.Parameters.AddWithValue("$s", sessionId);
        command.Parameters.AddWithValue("$c", SqliteDatabase.Now());
        command.ExecuteNonQuery();
    }

    public void UnmarkDeleted(string sessionId)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM SesjeUsuniete WHERE SessionId = $s";
        command.Parameters.AddWithValue("$s", sessionId);
        command.ExecuteNonQuery();
    }

    public bool IsDeleted(string sessionId)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM SesjeUsuniete WHERE SessionId = $s";
        command.Parameters.AddWithValue("$s", sessionId);
        return command.ExecuteScalar() is not null;
    }

    private static SessionOwner? Find(SqliteConnection connection, string sessionId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Tenant, UserId FROM WlascicieleSesji WHERE SessionId = $s";
        command.Parameters.AddWithValue("$s", sessionId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? new SessionOwner(reader.GetString(0), reader.GetString(1)) : null;
    }
}
