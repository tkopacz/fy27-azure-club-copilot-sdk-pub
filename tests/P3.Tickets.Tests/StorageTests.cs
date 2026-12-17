using AzureClub.Shared;
using AzureClub.Tickets.Storage;
using AzureClub.Tickets.Sessions;
using Microsoft.Data.Sqlite;

namespace P3.Tickets.Tests;

public class StorageTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Repo.Out("testy-p3"), Guid.NewGuid().ToString("N") + ".db");

    public void Dispose() => SqliteDatabase.DeleteFile(_dbPath);

    [Fact]
    public void Existing_database_missing_notes_table_is_migrated_before_notes_are_read()
    {
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _dbPath }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE Eskalacje (SessionId TEXT PRIMARY KEY, Tenant TEXT NOT NULL, UserId TEXT NOT NULL, Powod TEXT NOT NULL, Streszczenie TEXT NOT NULL, Utworzono TEXT NOT NULL)";
            command.ExecuteNonQuery();
        }

        var notes = new Notes(new SqliteDatabase(_dbPath));

        notes.All("contoso-anna-0123456789abcdef0123456789abcdef").ShouldBeEmpty();
    }

    [Fact]
    public void Session_owner_is_saved_and_read_by_second_instance_on_same_file()
    {
        var a = new SessionOwners(new SqliteDatabase(_dbPath));
        var b = new SessionOwners(new SqliteDatabase(_dbPath));
        var id = SessionIds.Create("contoso", "anna");

        a.Register(id, "contoso", "anna");

        var owner = b.Find(id);
        owner.ShouldNotBeNull();
        owner.Tenant.ShouldBe("contoso");
        owner.UserId.ShouldBe("anna");
    }

    [Fact]
    public void Unknown_session_has_no_owner_and_delete_clears_entry()
    {
        var owners = new SessionOwners(new SqliteDatabase(_dbPath));
        var id = SessionIds.Create("contoso", "piotr");

        owners.Find(id).ShouldBeNull();
        owners.Register(id, "contoso", "piotr");
        owners.Delete(id).ShouldBeTrue();
        owners.Find(id).ShouldBeNull();
        owners.Delete(id).ShouldBeFalse();
    }

    [Fact]
    public void Re_registering_same_id_by_another_user_is_rejected()
    {
        var owners = new SessionOwners(new SqliteDatabase(_dbPath));
        var id = SessionIds.Create("contoso", "anna");
        owners.Register(id, "contoso", "anna");

        Should.Throw<InvalidOperationException>(() => owners.Register(id, "contoso", "piotr"));
        owners.Find(id)!.UserId.ShouldBe("anna");
    }

    [Fact]
    public void Session_deleted_mark_is_visible_to_second_instance_and_can_be_undone()
    {
        var a = new SessionOwners(new SqliteDatabase(_dbPath));
        var b = new SessionOwners(new SqliteDatabase(_dbPath));
        var id = SessionIds.Create("contoso", "anna");

        b.IsDeleted(id).ShouldBeFalse();
        a.MarkDeleted(id);
        b.IsDeleted(id).ShouldBeTrue();
        a.UnmarkDeleted(id);
        b.IsDeleted(id).ShouldBeFalse();
    }

    [Fact]
    public void Delete_clears_escalations_and_notes_of_given_session_only()
    {
        var database = new SqliteDatabase(_dbPath);
        var escalations = new Escalations(database);
        var notes = new Notes(database);
        var anna = SessionIds.Create("contoso", "anna");
        var piotr = SessionIds.Create("contoso", "piotr");
        escalations.Submit(anna, "contoso", "anna", "powód", "streszczenie");
        escalations.Submit(piotr, "contoso", "piotr", "powód", "streszczenie");
        notes.Add(anna, "konsultant-l2", "notatka Anny");
        notes.Add(piotr, "konsultant-l2", "notatka Piotra");

        escalations.Delete(anna);
        notes.Delete(anna);

        escalations.Get(anna).ShouldBeNull();
        escalations.ListOpen().Select(e => e.SessionId).ShouldBe([piotr]);
        notes.All(anna).ShouldBeEmpty();
        notes.All(piotr).Count.ShouldBe(1);
    }

    [Fact]
    public void Notes_are_returned_in_order_and_after_given_id()
    {
        var notes = new Notes(new SqliteDatabase(_dbPath));
        var id = SessionIds.Create("contoso", "anna");

        var first = notes.Add(id, "konsultant-l2", "Kurier potwierdził uszkodzenie.");
        var second = notes.Add(id, "konsultant-l2", "Zwrot przyspieszony.");
        notes.Add(SessionIds.Create("contoso", "piotr"), "konsultant-l2", "Cudza notatka.");

        notes.All(id).Select(n => n.Text).ShouldBe(["Kurier potwierdził uszkodzenie.", "Zwrot przyspieszony."]);
        notes.Since(id, first).Select(n => n.Id).ShouldBe([second]);
        notes.Since(id, second).ShouldBeEmpty();
    }

    [Fact]
    public void Escalation_is_saved_once_and_open_ones_include_summary()
    {
        var escalations = new Escalations(new SqliteDatabase(_dbPath));
        var id = SessionIds.Create("contoso", "anna");

        escalations.Submit(id, "contoso", "anna", "klient prosi o przyspieszenie", "Klient: paczka 4711 uszkodzona.").ShouldBeTrue();
        escalations.Submit(id, "contoso", "anna", "jeszcze raz", "inne").ShouldBeFalse();

        var open = escalations.ListOpen();
        open.Count.ShouldBe(1);
        open[0].SessionId.ShouldBe(id);
        open[0].Summary.ShouldContain("4711");
        escalations.Get(id)!.Reason.ShouldBe("klient prosi o przyspieszenie");
    }
}

public class SessionIdsTests
{
    [Fact]
    public void Id_has_tenant_user_guid_form_and_can_be_parsed()
    {
        var id = SessionIds.Create("contoso", "anna");

        id.ShouldMatch("^contoso-anna-[0-9a-f]{32}$");
        SessionIds.Parse(id).ShouldBe(("contoso", "anna"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("contoso-anna")]
    [InlineData("contoso-anna-xyz")]
    [InlineData("../contoso-anna-0123456789abcdef0123456789abcdef")]
    [InlineData("contoso-anna-0123456789abcdef0123456789abcdef/../x")]
    public void Invalid_id_is_not_recognized(string id)
    {
        SessionIds.Parse(id).ShouldBeNull();
    }

    [Theory]
    [InlineData("con-toso", "anna")]
    [InlineData("contoso", "an na")]
    [InlineData("contoso", "")]
    public void Tenant_and_user_with_forbidden_characters_are_rejected(string tenant, string user)
    {
        Should.Throw<ArgumentException>(() => SessionIds.Create(tenant, user));
    }
}
