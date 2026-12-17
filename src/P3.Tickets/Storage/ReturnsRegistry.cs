using Microsoft.Data.Sqlite;

namespace AzureClub.Tickets.Storage;

public sealed record ReturnRegistrationResult(string Rma, bool IsNew);

/// <summary>Zwroty zapisane w SQLite: numer RMA przydzielany od RMA-0412, idempotentnie dla zamówienia (ponowne wywołanie zwraca ten sam numer).</summary>
public sealed class ReturnsRegistry(SqliteDatabase database)
{
    private const int FirstNumber = 412;

    public ReturnRegistrationResult Register(int orderId, string userId, string reason)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction(deferred: false);

        using (var find = connection.CreateCommand())
        {
            find.Transaction = transaction;
            find.CommandText = "SELECT Numer FROM Zwroty WHERE ZamowienieId = $z";
            find.Parameters.AddWithValue("$z", orderId);
            if (find.ExecuteScalar() is long existing)
                return new ReturnRegistrationResult(Format(existing), IsNew: false);
        }

        using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = """
            INSERT INTO Zwroty (Numer, ZamowienieId, UserId, Powod, Utworzono)
            VALUES (COALESCE((SELECT MAX(Numer) FROM Zwroty), $start - 1) + 1, $z, $u, $p, $c)
            RETURNING Numer
            """;
        insert.Parameters.AddWithValue("$start", FirstNumber);
        insert.Parameters.AddWithValue("$z", orderId);
        insert.Parameters.AddWithValue("$u", userId);
        insert.Parameters.AddWithValue("$p", reason);
        insert.Parameters.AddWithValue("$c", SqliteDatabase.Now());
        var number = (long)insert.ExecuteScalar()!;
        transaction.Commit();
        return new ReturnRegistrationResult(Format(number), IsNew: true);
    }

    private static string Format(long number) => $"RMA-{number:0000}";
}
