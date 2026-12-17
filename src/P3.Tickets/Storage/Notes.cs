using Microsoft.Data.Sqlite;

namespace AzureClub.Tickets.Storage;

public sealed record Note(long Id, string SessionId, string Author, string Text, string CreatedAt);

/// <summary>Notatki konsultanta do sesji klienta; zapis w SQLite jest widoczny w obu instancjach (strumień SSE odpytuje tabelę).</summary>
public sealed class Notes(SqliteDatabase database)
{
    public long Add(string sessionId, string author, string text)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO Notatki (SessionId, Autor, Tekst, Utworzono) VALUES ($s, $a, $t, $c) RETURNING Id";
        command.Parameters.AddWithValue("$s", sessionId);
        command.Parameters.AddWithValue("$a", author);
        command.Parameters.AddWithValue("$t", text);
        command.Parameters.AddWithValue("$c", SqliteDatabase.Now());
        return (long)command.ExecuteScalar()!;
    }

    public IReadOnlyList<Note> All(string sessionId) => Since(sessionId, 0);

    public int Delete(string sessionId)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM Notatki WHERE SessionId = $s";
        command.Parameters.AddWithValue("$s", sessionId);
        return command.ExecuteNonQuery();
    }

    public IReadOnlyList<Note> Since(string sessionId, long afterId)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Id, SessionId, Autor, Tekst, Utworzono FROM Notatki WHERE SessionId = $s AND Id > $id ORDER BY Id";
        command.Parameters.AddWithValue("$s", sessionId);
        command.Parameters.AddWithValue("$id", afterId);
        var result = new List<Note>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
            result.Add(new Note(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4)));
        return result;
    }
}
