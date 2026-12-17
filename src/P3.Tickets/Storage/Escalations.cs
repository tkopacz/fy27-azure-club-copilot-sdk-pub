using Microsoft.Data.Sqlite;

namespace AzureClub.Tickets.Storage;

public sealed record Escalation(string SessionId, string Tenant, string UserId, string Reason, string Summary, string CreatedAt);

/// <summary>Zgłoszenia klientów przekazane do konsultanta L2 (jedno na sesję) wraz ze streszczeniem rozmowy.</summary>
public sealed class Escalations(SqliteDatabase database)
{
    public bool Submit(string sessionId, string tenant, string userId, string reason, string summary)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT OR IGNORE INTO Eskalacje (SessionId, Tenant, UserId, Powod, Streszczenie, Utworzono)
            VALUES ($s, $t, $u, $p, $r, $c)
            """;
        command.Parameters.AddWithValue("$s", sessionId);
        command.Parameters.AddWithValue("$t", tenant);
        command.Parameters.AddWithValue("$u", userId);
        command.Parameters.AddWithValue("$p", reason);
        command.Parameters.AddWithValue("$r", summary);
        command.Parameters.AddWithValue("$c", SqliteDatabase.Now());
        return command.ExecuteNonQuery() > 0;
    }

    public IReadOnlyList<Escalation> ListOpen()
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT SessionId, Tenant, UserId, Powod, Streszczenie, Utworzono FROM Eskalacje ORDER BY Utworzono";
        return ReadAll(command);
    }

    public bool Delete(string sessionId)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM Eskalacje WHERE SessionId = $s";
        command.Parameters.AddWithValue("$s", sessionId);
        return command.ExecuteNonQuery() > 0;
    }

    public Escalation? Get(string sessionId)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT SessionId, Tenant, UserId, Powod, Streszczenie, Utworzono FROM Eskalacje WHERE SessionId = $s";
        command.Parameters.AddWithValue("$s", sessionId);
        return ReadAll(command).SingleOrDefault();
    }

    private static List<Escalation> ReadAll(SqliteCommand command)
    {
        var result = new List<Escalation>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
            result.Add(new Escalation(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetString(5)));
        return result;
    }
}
