using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AzureClub.Shared;
using AzureClub.Tickets.Storage;
using AzureClub.Tickets.Sessions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace P3.Tickets.Tests;

/// <summary>Runtime zastępczy: liczy każde wywołanie, żeby testy mogły dowieść „żadnego wywołania runtime” dla żądań nie-właściciela.</summary>
public sealed class FakeRuntime(EventStream stream) : ISessionRuntime
{
    private int _calls;

    public int CallCount => Volatile.Read(ref _calls);
    public List<string> Log { get; } = [];

    private void Record(string entry)
    {
        Interlocked.Increment(ref _calls);
        lock (Log) Log.Add(entry);
    }

    public Task CreateAsync(SessionContext ctx, CancellationToken ct)
    {
        Record("utworz " + ctx.SessionId);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<HistoryMessage>> OpenAsync(SessionContext ctx, CancellationToken ct)
    {
        Record("otworz " + ctx.SessionId);
        return Task.FromResult<IReadOnlyList<HistoryMessage>>([new("user", "Paczka z zamówienia 4711 przyszła uszkodzona."), new("assistant", "Sprawdzam zamówienie.")]);
    }

    public Task<string?> SendAsync(SessionContext ctx, string text, bool wait, CancellationToken ct)
    {
        Record("wyslij " + ctx.SessionId);
        stream.Publish(ctx.SessionId, new UiEvent("delta", new { tekst = "Odpowiedź" }));
        return Task.FromResult<string?>(wait ? "Odpowiedź" : null);
    }

    public Task DeleteAsync(SessionContext ctx, CancellationToken ct)
    {
        Record("usun " + ctx.SessionId);
        return Task.CompletedTask;
    }
}

public sealed class P3Factory : WebApplicationFactory<Program>
{
    private readonly string _dbPath = Path.Combine(Repo.Out("testy-p3"), Guid.NewGuid().ToString("N") + ".db");

    public FakeRuntime Runtime => Services.GetRequiredService<FakeRuntime>();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["P3:SciezkaSqlite"] = _dbPath,
            ["P3:Zgoda:LimitSekund"] = "30",
            ["Telemetria:Wlaczona"] = "false",
        }));
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<FakeRuntime>();
            services.AddSingleton<ISessionRuntime>(sp => sp.GetRequiredService<FakeRuntime>());
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) SqliteDatabase.DeleteFile(_dbPath);
    }
}

public sealed class SessionEndpointsTests : IClassFixture<P3Factory>
{
    private readonly P3Factory _factory;

    public SessionEndpointsTests(P3Factory factory) => _factory = factory;

    private async Task<HttpClient> LoggedInClientAsync(string user)
    {
        var client = _factory.CreateClient();
        var response = await client.GetAsync($"/zaloguj?u={user}");
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return client;
    }

    private string RegisterSession(string tenant, string user)
    {
        var id = SessionIds.Create(tenant, user);
        _factory.Services.GetRequiredService<SessionOwners>().Register(id, tenant, user);
        return id;
    }

    [Fact]
    public async Task Creating_session_without_login_is_401_with_zero_runtime_calls()
    {
        var before = _factory.Runtime.CallCount;

        var response = await _factory.CreateClient().PostAsync("/sesje", null);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        _factory.Runtime.CallCount.ShouldBe(before);
    }

    [Fact]
    public async Task Unknown_user_cannot_log_in()
    {
        (await _factory.CreateClient().GetAsync("/zaloguj?u=intruz")).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Anna_creates_session_with_tenant_user_guid_id_and_becomes_its_owner()
    {
        using var anna = await LoggedInClientAsync("anna");

        var response = await anna.PostAsync("/sesje", null);

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
        id.ShouldMatch("^contoso-anna-[0-9a-f]{32}$");
        var owner = _factory.Services.GetRequiredService<SessionOwners>().Find(id);
        owner.ShouldNotBeNull();
        owner.UserId.ShouldBe("anna");
        _factory.Runtime.Log.ShouldContain("utworz " + id);
    }

    [Fact]
    public async Task Owner_opens_session_and_gets_history_resumed_by_runtime()
    {
        var id = RegisterSession("contoso", "anna");
        using var anna = await LoggedInClientAsync("anna");

        var response = await anna.GetAsync($"/sesje/{id}");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        json.GetProperty("id").GetString().ShouldBe(id);
        json.GetProperty("liczbaWiadomosci").GetInt32().ShouldBe(2);
        json.GetProperty("historia")[0].GetProperty("tekst").GetString()!.ShouldContain("4711");
        _factory.Runtime.Log.ShouldContain("otworz " + id);
    }

    [Fact]
    public async Task Non_owner_gets_403_and_runtime_is_never_called()
    {
        using var factory = new P3Factory();
        var id = SessionIds.Create("contoso", "anna");
        factory.Services.GetRequiredService<SessionOwners>().Register(id, "contoso", "anna");
        using var piotr = factory.CreateClient();
        (await piotr.GetAsync("/zaloguj?u=piotr")).EnsureSuccessStatusCode();

        var response = await piotr.GetAsync($"/sesje/{id}");

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        factory.Runtime.CallCount.ShouldBe(0);
        factory.Runtime.Log.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("GET", "")]
    [InlineData("POST", "/wiadomosci")]
    [InlineData("GET", "/zdarzenia")]
    [InlineData("POST", "/zgody/cokolwiek")]
    [InlineData("POST", "/eskaluj")]
    [InlineData("GET", "/notatki")]
    [InlineData("DELETE", "")]
    public async Task Every_access_to_Annas_session_by_Piotr_is_403_without_runtime_calls(string method, string suffix)
    {
        using var factory = new P3Factory();
        var id = SessionIds.Create("contoso", "anna");
        factory.Services.GetRequiredService<SessionOwners>().Register(id, "contoso", "anna");
        using var piotr = factory.CreateClient();
        (await piotr.GetAsync("/zaloguj?u=piotr")).EnsureSuccessStatusCode();
        var request = new HttpRequestMessage(new HttpMethod(method), $"/sesje/{id}{suffix}");
        if (method == "POST") request.Content = JsonContent.Create(new { tekst = "x", powod = "x", decyzja = "zgoda" });

        var response = await piotr.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        factory.Runtime.CallCount.ShouldBe(0);
        factory.Services.GetRequiredService<SessionOwners>().Find(id).ShouldNotBeNull();
    }

    [Theory]
    [InlineData("contoso-anna-00000000000000000000000000000000")]
    [InlineData("..%2F..%2Fx")]
    [InlineData("nie-sesja")]
    public async Task Unknown_and_malformed_ids_are_403_without_runtime_calls(string id)
    {
        using var factory = new P3Factory();
        using var anna = factory.CreateClient();
        (await anna.GetAsync("/zaloguj?u=anna")).EnsureSuccessStatusCode();

        var response = await anna.GetAsync($"/sesje/{id}");

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        factory.Runtime.CallCount.ShouldBe(0);
    }

    [Fact]
    public async Task Session_access_without_login_is_401_without_runtime_calls()
    {
        using var factory = new P3Factory();
        var id = SessionIds.Create("contoso", "anna");
        factory.Services.GetRequiredService<SessionOwners>().Register(id, "contoso", "anna");

        (await factory.CreateClient().GetAsync($"/sesje/{id}")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        factory.Runtime.CallCount.ShouldBe(0);
    }

    [Fact]
    public async Task Owner_message_reaches_runtime_and_wait_mode_returns_answer()
    {
        var id = RegisterSession("contoso", "anna");
        using var anna = await LoggedInClientAsync("anna");

        var response = await anna.PostAsJsonAsync($"/sesje/{id}/wiadomosci", new { tekst = "Na czym skończyliśmy?", czekaj = true });

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("odpowiedz").GetString().ShouldBe("Odpowiedź");
        _factory.Runtime.Log.ShouldContain("wyslij " + id);
    }

    [Fact]
    public async Task Empty_message_is_400()
    {
        var id = RegisterSession("contoso", "anna");
        using var anna = await LoggedInClientAsync("anna");

        (await anna.PostAsJsonAsync($"/sesje/{id}/wiadomosci", new { tekst = "  " })).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Session_delete_by_owner_calls_runtime_and_removes_owner_entry()
    {
        var id = RegisterSession("contoso", "anna");
        using var anna = await LoggedInClientAsync("anna");

        var response = await anna.DeleteAsync($"/sesje/{id}");

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        _factory.Runtime.Log.ShouldContain("usun " + id);
        _factory.Services.GetRequiredService<SessionOwners>().Find(id).ShouldBeNull();
        (await anna.GetAsync($"/sesje/{id}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Session_delete_also_removes_escalation_and_consultant_notes()
    {
        var id = RegisterSession("contoso", "anna");
        using var anna = await LoggedInClientAsync("anna");
        (await anna.PostAsJsonAsync($"/sesje/{id}/eskaluj", new { powod = "proszę o przyspieszenie zwrotu" })).StatusCode.ShouldBe(HttpStatusCode.Accepted);
        _factory.Services.GetRequiredService<Notes>().Add(id, "konsultant-l2", "Kurier potwierdził uszkodzenie.");

        (await anna.DeleteAsync($"/sesje/{id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        _factory.Services.GetRequiredService<Escalations>().Get(id).ShouldBeNull();
        _factory.Services.GetRequiredService<Notes>().All(id).ShouldBeEmpty();
    }

    [Fact]
    public async Task Consent_decision_unblocks_owner_request_only()
    {
        var id = RegisterSession("contoso", "anna");
        var broker = _factory.Services.GetRequiredService<ConsentBroker>();
        ConsentRequest? request = null;
        var pending = broker.RequestAsync(id, "create_return", "Zwrot 4711", null, p => request = p, CancellationToken.None);
        using var anna = await LoggedInClientAsync("anna");

        var response = await anna.PostAsJsonAsync($"/sesje/{id}/zgody/{request!.Id}", new { decyzja = "zgoda" });

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await pending).ShouldBe(ConsentDecision.Granted);
    }

    [Fact]
    public async Task Unknown_consent_decision_is_400_and_request_stays_pending()
    {
        var id = RegisterSession("contoso", "anna");
        var broker = _factory.Services.GetRequiredService<ConsentBroker>();
        ConsentRequest? request = null;
        _ = broker.RequestAsync(id, "create_return", "Zwrot 4711", null, p => request = p, CancellationToken.None);
        using var anna = await LoggedInClientAsync("anna");

        var response = await anna.PostAsJsonAsync($"/sesje/{id}/zgody/{request!.Id}", new { decyzja = "moze" });

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        broker.Pending(id).Count.ShouldBe(1);
        broker.Resolve(id, request.Id, granted: false);
    }

    [Fact]
    public async Task Escalation_to_L2_saves_ticket_with_history_summary_once()
    {
        var id = RegisterSession("contoso", "anna");
        using var anna = await LoggedInClientAsync("anna");

        var first = await anna.PostAsJsonAsync($"/sesje/{id}/eskaluj", new { powod = "proszę o przyspieszenie zwrotu" });
        var second = await anna.PostAsJsonAsync($"/sesje/{id}/eskaluj", new { powod = "jeszcze raz" });

        first.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        second.StatusCode.ShouldBe(HttpStatusCode.OK);
        var escalation = _factory.Services.GetRequiredService<Escalations>().Get(id);
        escalation.ShouldNotBeNull();
        escalation.Reason.ShouldBe("proszę o przyspieszenie zwrotu");
        escalation.Summary.ShouldContain("4711");
    }

    [Fact]
    public async Task Consultant_note_is_visible_to_owner_in_list_and_SSE_stream()
    {
        var id = RegisterSession("contoso", "anna");
        using var anna = await LoggedInClientAsync("anna");
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/sesje/{id}/zdarzenia");
        using var response = await anna.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("text/event-stream");

        _factory.Services.GetRequiredService<Notes>().Add(id, "konsultant-l2", "Kurier potwierdził uszkodzenie; zwrot przyspieszony.");

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var stream = await response.Content.ReadAsStreamAsync(cts.Token);
        using var reader = new StreamReader(stream);
        var lines = new List<string>();
        while (!lines.Any(w => w.StartsWith("data:", StringComparison.Ordinal) && w.Contains("zwrot przyspieszony", StringComparison.Ordinal)))
        {
            var line = await reader.ReadLineAsync(cts.Token);
            line.ShouldNotBeNull();
            lines.Add(line);
        }

        lines.ShouldContain("event: notatka");
        var list = await anna.GetFromJsonAsync<JsonElement>($"/sesje/{id}/notatki");
        list.GetArrayLength().ShouldBe(1);
    }

    [Fact]
    public async Task SSE_stream_after_reconnect_delivers_notes_added_during_gap()
    {
        var id = RegisterSession("contoso", "anna");
        var notes = _factory.Services.GetRequiredService<Notes>();
        var received = notes.Add(id, "konsultant-l2", "Notatka odebrana przed przerwą.");
        notes.Add(id, "konsultant-l2", "Notatka z czasu przerwy.");
        using var anna = await LoggedInClientAsync("anna");
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/sesje/{id}/zdarzenia");
        request.Headers.Add("Last-Event-ID", received.ToString());
        using var response = await anna.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var stream = await response.Content.ReadAsStreamAsync(cts.Token);
        using var reader = new StreamReader(stream);
        var lines = new List<string>();
        while (!lines.Any(w => w.StartsWith("data:", StringComparison.Ordinal)))
        {
            var line = await reader.ReadLineAsync(cts.Token);
            line.ShouldNotBeNull();
            lines.Add(line);
        }

        lines.Any(w => w.Contains("z czasu przerwy", StringComparison.Ordinal)).ShouldBeTrue();
        lines.Any(w => w.Contains("odebrana przed przerwą", StringComparison.Ordinal)).ShouldBeFalse();
        lines.ShouldContain(w => w.StartsWith("id: ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SSE_stream_forwards_owner_runtime_events()
    {
        var id = RegisterSession("contoso", "anna");
        using var anna = await LoggedInClientAsync("anna");
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/sesje/{id}/zdarzenia");
        using var response = await anna.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);

        (await anna.PostAsJsonAsync($"/sesje/{id}/wiadomosci", new { tekst = "Dzień dobry" })).EnsureSuccessStatusCode();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var stream = await response.Content.ReadAsStreamAsync(cts.Token);
        using var reader = new StreamReader(stream);
        var lines = new List<string>();
        while (!lines.Contains("event: delta"))
        {
            var line = await reader.ReadLineAsync(cts.Token);
            line.ShouldNotBeNull();
            lines.Add(line);
        }
    }

    [Fact]
    public async Task Home_page_lists_instance_addresses_for_failover()
    {
        var response = await _factory.CreateClient().GetAsync("/");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var html = await response.Content.ReadAsStringAsync();
        html.ShouldContain("Contoso Sklep");
        html.ShouldContain("http://localhost:5001");
        html.ShouldContain("http://localhost:5002");
    }
}
