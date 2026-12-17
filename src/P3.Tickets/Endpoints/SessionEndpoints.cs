using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AzureClub.Shared;
using AzureClub.Tickets.Data;
using AzureClub.Tickets.Storage;
using AzureClub.Tickets.Sessions;

namespace AzureClub.Tickets.Endpoints;

public sealed record MessageRequest([property: JsonPropertyName("tekst")] string? Text, [property: JsonPropertyName("czekaj")] bool Wait = false);

public sealed record ConsentDecisionRequest([property: JsonPropertyName("decyzja")] string? Decision);

public sealed record EscalationRequest([property: JsonPropertyName("powod")] string? Reason);

/// <summary>
/// Granica HTTP. Każda trasa sesji najpierw sprawdza cookie i właściciela w <see cref="SessionOwners"/> (401/403),
/// a dopiero potem dotyka <see cref="ISessionRuntime"/>, więc nie-właściciel nigdy nie wywołuje runtime.
/// </summary>
public static class SessionEndpoints
{
    public const string Cookie = "userId";
    private const int MaxMessageLength = 4000;

    private sealed record Access(SessionContext? Context, IResult? Denial);

    public static void MapSessionEndpoints(this WebApplication app)
    {
        app.MapGet("/zdrowie", () => Results.Ok(new { status = "ok" }));

        app.MapGet("/zaloguj", (string? u, HttpContext http, ShopData data) =>
        {
            var customer = data.Customers.FirstOrDefault(k => k.Id == u);
            if (customer is null) return Results.BadRequest(new { blad = "Nieznany użytkownik demonstracyjny." });
            // Uproszczone uwierzytelnienie demonstracyjne: w produkcji tożsamość pochodzi z Entra ID / OIDC.
            http.Response.Cookies.Append(Cookie, customer.Id, new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Lax,
                Path = "/",
                MaxAge = TimeSpan.FromHours(8),
            });
            return Results.Redirect("/");
        });

        app.MapPost("/sesje", async (HttpContext http, ShopData data, SessionOwners owners, ISessionRuntime runtime, P3Options options) =>
        {
            if (LoggedInUserId(http, data) is not { } userId) return Results.Unauthorized();
            var id = SessionIds.Create(options.Tenant, userId);
            owners.Register(id, options.Tenant, userId);
            try
            {
                await runtime.CreateAsync(new SessionContext(id, options.Tenant, userId), http.RequestAborted);
            }
            catch
            {
                owners.Delete(id);
                throw;
            }
            return Results.Created($"/sesje/{id}", new { id });
        });

        app.MapGet("/sesje/{id}", async (string id, HttpContext http, ShopData data, SessionOwners owners, ISessionRuntime runtime) =>
        {
            var access = CheckAccess(http, id, data, owners);
            if (access.Denial is not null) return access.Denial;
            var history = await runtime.OpenAsync(access.Context!, http.RequestAborted);
            return Results.Ok(new { id, liczbaWiadomosci = history.Count, historia = history });
        });

        app.MapPost("/sesje/{id}/wiadomosci", async (string id, MessageRequest request, HttpContext http, ShopData data,
            SessionOwners owners, ISessionRuntime runtime) =>
        {
            var access = CheckAccess(http, id, data, owners);
            if (access.Denial is not null) return access.Denial;
            if (string.IsNullOrWhiteSpace(request.Text)) return Results.BadRequest(new { blad = "Wiadomość nie może być pusta." });
            if (request.Text.Length > MaxMessageLength) return Results.BadRequest(new { blad = $"Wiadomość jest dłuższa niż {MaxMessageLength} znaków." });

            var answer = await runtime.SendAsync(access.Context!, request.Text.Trim(), request.Wait, http.RequestAborted);
            return request.Wait ? Results.Ok(new { odpowiedz = answer }) : Results.Accepted();
        });

        app.MapGet("/sesje/{id}/zdarzenia", async (string id, HttpContext http, ShopData data, SessionOwners owners,
            EventStream stream, Notes notes) =>
        {
            var access = CheckAccess(http, id, data, owners);
            if (access.Denial is not null)
            {
                await access.Denial.ExecuteAsync(http);
                return;
            }
            await StreamEventsAsync(http, id, stream, notes);
        });

        app.MapGet("/sesje/{id}/zgody", (string id, HttpContext http, ShopData data, SessionOwners owners, ConsentBroker broker, P3Options options) =>
        {
            var access = CheckAccess(http, id, data, owners);
            if (access.Denial is not null) return access.Denial;
            return Results.Ok(broker.Pending(id).Select(p => new
            {
                id = p.Id, narzedzie = p.ToolName, opis = p.Description, argumenty = p.Arguments, limitSekund = options.Consent.TimeoutSeconds,
            }));
        });

        app.MapPost("/sesje/{id}/zgody/{consentId}", (string id, string consentId, ConsentDecisionRequest request, HttpContext http, ShopData data,
            SessionOwners owners, ConsentBroker broker) =>
        {
            var access = CheckAccess(http, id, data, owners);
            if (access.Denial is not null) return access.Denial;
            var granted = request.Decision switch
            {
                "zgoda" => true,
                "odmowa" => false,
                _ => (bool?)null,
            };
            if (granted is null) return Results.BadRequest(new { blad = "Decyzja musi mieć wartość „zgoda” albo „odmowa”." });
            return broker.Resolve(id, consentId, granted.Value) ? Results.Ok(new { decyzja = request.Decision }) : Results.NotFound();
        });

        app.MapPost("/sesje/{id}/eskaluj", async (string id, EscalationRequest request, HttpContext http, ShopData data,
            SessionOwners owners, ISessionRuntime runtime, Escalations escalations, EventStream stream) =>
        {
            var access = CheckAccess(http, id, data, owners);
            if (access.Denial is not null) return access.Denial;
            var ctx = access.Context!;
            if (string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Length > 500)
                return Results.BadRequest(new { blad = "Podaj powód eskalacji (do 500 znaków)." });
            if (escalations.Get(id) is not null) return Results.Ok(new { status = "juz_zgloszona" });

            var history = await runtime.OpenAsync(ctx, http.RequestAborted);
            var created = escalations.Submit(id, ctx.Tenant, ctx.UserId, request.Reason.Trim(), Summarize(history));
            if (!created) return Results.Ok(new { status = "juz_zgloszona" });

            stream.Publish(id, new UiEvent("eskalacja", new { powod = request.Reason.Trim() }));
            return Results.Accepted(value: new { status = "zgloszona" });
        });

        app.MapGet("/sesje/{id}/notatki", (string id, HttpContext http, ShopData data, SessionOwners owners, Notes notes) =>
        {
            var access = CheckAccess(http, id, data, owners);
            if (access.Denial is not null) return access.Denial;
            return Results.Ok(notes.All(id).Select(n => new { id = n.Id, autor = n.Author, tekst = n.Text, utworzono = n.CreatedAt }));
        });

        app.MapDelete("/sesje/{id}", async (string id, HttpContext http, ShopData data, SessionOwners owners, ISessionRuntime runtime,
            Escalations escalations, Notes notes) =>
        {
            var access = CheckAccess(http, id, data, owners);
            if (access.Denial is not null) return access.Denial;
            // Usuwanie nie jest przerywane zamknięciem karty: połowiczne usunięcie zostawiłoby bloby i dane konsultanta bez właściciela.
            await runtime.DeleteAsync(access.Context!, CancellationToken.None);
            escalations.Delete(id);
            notes.Delete(id);
            owners.Delete(id);
            return Results.NoContent();
        });
    }

    private static string? LoggedInUserId(HttpContext http, ShopData data) =>
        http.Request.Cookies.TryGetValue(Cookie, out var u) && data.Customers.Any(k => k.Id == u) ? u : null;

    /// <summary>401 bez logowania; 403, gdy sesja nie istnieje, ma obcy identyfikator lub należy do kogoś innego.</summary>
    private static Access CheckAccess(HttpContext http, string id, ShopData data, SessionOwners owners)
    {
        if (LoggedInUserId(http, data) is not { } userId) return new Access(null, Results.Unauthorized());
        var parsed = SessionIds.Parse(id);
        var owner = parsed is null ? null : owners.Find(id);
        if (parsed is not { } r || owner is null || owner.UserId != userId || r.UserId != userId || r.Tenant != owner.Tenant)
            return new Access(null, Results.StatusCode(StatusCodes.Status403Forbidden));
        return new Access(new SessionContext(id, owner.Tenant, owner.UserId), null);
    }

    private static string Summarize(IReadOnlyList<HistoryMessage> history)
    {
        var text = string.Join('\n', history.TakeLast(8).Select(w => (w.Role == "user" ? "Klient: " : "Asystent: ") + w.Text));
        return text.Length <= 1500 ? text : text[^1500..];
    }

    private static async Task StreamEventsAsync(HttpContext http, string id, EventStream stream, Notes notes)
    {
        var ct = http.RequestAborted;
        using var subscription = stream.Subscribe(id);
        var lastNoteId = long.TryParse(http.Request.Headers["Last-Event-ID"].FirstOrDefault(), out var received) && received >= 0
            ? received
            : notes.All(id).Select(n => n.Id).DefaultIfEmpty(0).Max();

        http.Response.Headers.ContentType = "text/event-stream";
        http.Response.Headers.CacheControl = "no-cache";
        http.Response.Headers["X-Accel-Buffering"] = "no";
        await WriteAsync(http, ": połączono\n\n", ct);

        var lastSignal = DateTimeOffset.UtcNow;
        while (!ct.IsCancellationRequested)
        {
            using var tick = CancellationTokenSource.CreateLinkedTokenSource(ct);
            tick.CancelAfter(TimeSpan.FromSeconds(1));
            try
            {
                if (!await subscription.Reader.WaitToReadAsync(tick.Token)) break;
                while (subscription.Reader.TryRead(out var evt))
                    await WriteAsync(http, Frame(evt.Type, evt.Data), ct);
                lastSignal = DateTimeOffset.UtcNow;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
            }
            catch (OperationCanceledException)
            {
                break;
            }

            // Notatki konsultanta powstają w innej instancji (host AHP), więc strumień sprawdza wspólną bazę SQLite.
            foreach (var note in notes.Since(id, lastNoteId))
            {
                lastNoteId = note.Id;
                await WriteAsync(http, Frame("notatka", new { id = note.Id, autor = note.Author, tekst = note.Text, utworzono = note.CreatedAt }, note.Id), ct);
                lastSignal = DateTimeOffset.UtcNow;
            }

            if (DateTimeOffset.UtcNow - lastSignal > TimeSpan.FromSeconds(15))
            {
                await WriteAsync(http, ": ping\n\n", ct);
                lastSignal = DateTimeOffset.UtcNow;
            }
        }
    }

    // Pole id: pozwala przeglądarce po ponownym połączeniu wysłać Last-Event-ID i nie zgubić notatek z czasu przerwy.
    private static string Frame(string type, object data, long? id = null) =>
        (id is null ? "" : $"id: {id}\n") + $"event: {type}\ndata: {Json.Serialize(data)}\n\n";

    private static async Task WriteAsync(HttpContext http, string frame, CancellationToken ct)
    {
        await http.Response.WriteAsync(frame, Encoding.UTF8, ct);
        await http.Response.Body.FlushAsync(ct);
    }
}
