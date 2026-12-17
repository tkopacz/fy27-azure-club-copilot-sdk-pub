using Microsoft.Data.Sqlite;

namespace AzureClub.Tickets.Storage;

/// <summary>
/// Plik SQLite współdzielony przez obie instancje aplikacji: właściciele sesji, zwroty, eskalacje i notatki konsultanta.
/// Tryb WAL i oczekiwanie na blokadę pozwalają na zapisy z dwóch procesów.
/// </summary>
public sealed class SqliteDatabase
{
    private readonly string _connectionString;

    public SqliteDatabase(string path)
    {
        FilePath = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = FilePath, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false }.ToString();
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS WlascicieleSesji (
                SessionId TEXT PRIMARY KEY,
                Tenant TEXT NOT NULL,
                UserId TEXT NOT NULL,
                Utworzono TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS Zwroty (
                Numer INTEGER PRIMARY KEY,
                ZamowienieId INTEGER NOT NULL UNIQUE,
                UserId TEXT NOT NULL,
                Powod TEXT NOT NULL,
                Utworzono TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS Eskalacje (
                SessionId TEXT PRIMARY KEY,
                Tenant TEXT NOT NULL,
                UserId TEXT NOT NULL,
                Powod TEXT NOT NULL,
                Streszczenie TEXT NOT NULL,
                Utworzono TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS Notatki (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                SessionId TEXT NOT NULL,
                Autor TEXT NOT NULL,
                Tekst TEXT NOT NULL,
                Utworzono TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS SesjeUsuniete (
                SessionId TEXT PRIMARY KEY,
                Usunieto TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS IX_Notatki_Sesja ON Notatki (SessionId, Id);
            """;
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    public string FilePath { get; }

    public SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var pragmas = connection.CreateCommand();
        pragmas.CommandText = "PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000; PRAGMA synchronous=NORMAL;";
        pragmas.ExecuteNonQuery();
        return connection;
    }

    public static void DeleteFile(string path)
    {
        SqliteConnection.ClearAllPools();
        foreach (var file in new[] { path, path + "-wal", path + "-shm" })
        {
            try { File.Delete(file); }
            catch (IOException) { }
        }
    }

    internal static string Now() => DateTimeOffset.UtcNow.ToString("O");
}
