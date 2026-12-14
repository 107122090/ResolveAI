using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = 24_000);
var connection = builder.Configuration.GetConnectionString("Tickets")
    ?? throw new InvalidOperationException("Configure ConnectionStrings__Tickets.");
builder.Services.AddSingleton(NpgsqlDataSource.Create(connection));
builder.Services.AddSingleton<TicketStore>();
builder.Services.AddHttpClient("ai", client =>
{
    client.BaseAddress = new Uri(builder.Configuration["AI_URL"] ?? "http://localhost:8000");
    client.Timeout = TimeSpan.FromSeconds(70);
});
var app = builder.Build();
await app.Services.GetRequiredService<TicketStore>().Initialize();

app.MapGet("/api/health", () => Results.Ok(new { status = "ok" }));
app.MapGet("/api/tickets", async (TicketStore store, CancellationToken ct) => Results.Ok(await store.All(ct)));
app.MapGet("/api/tickets/{id:guid}", async (Guid id, TicketStore store, CancellationToken ct) =>
    await store.Get(id, ct) is { } ticket ? Results.Ok(ticket) : Results.NotFound());
app.MapPost("/api/tickets", async (NewTicket input, TicketStore store, CancellationToken ct) =>
{
    var subject = input.Subject?.Trim() ?? "";
    var description = input.Description?.Trim() ?? "";
    if (subject.Length is < 4 or > 120 || description.Length is < 8 or > 4000)
        return Results.BadRequest(new { error = "Use a 4–120 character subject and an 8–4000 character description." });
    var ticket = new Ticket(Guid.NewGuid(), subject, description, "Open", 0, null, null,
        null, DateTimeOffset.UtcNow, [new HistoryEvent("Created", null, DateTimeOffset.UtcNow)]);
    await store.Save(ticket, null, ct);
    return Results.Created($"/api/tickets/{ticket.Id}", ticket);
});
app.MapPost("/api/tickets/{id:guid}/analyze", async (Guid id, TicketStore store, IHttpClientFactory clients, CancellationToken ct) =>
{
    var ticket = await store.Get(id, ct);
    if (ticket is null) return Results.NotFound();
    if (ticket.Status is not ("Open" or "Needs review"))
        return Results.Conflict(new { error = "Only open tickets or drafts awaiting review can be analyzed." });
    try
    {
        using var response = await clients.CreateClient("ai").PostAsJsonAsync("/analyze",
            new { ticket.Subject, ticket.Description }, ct);
        if (!response.IsSuccessStatusCode)
            return Results.Problem("The AI service could not analyze this ticket.", statusCode: 502);
        var analysis = await response.Content.ReadFromJsonAsync<Analysis>(cancellationToken: ct);
        if (analysis is null || string.IsNullOrWhiteSpace(analysis.Draft))
            return Results.Problem("The AI service returned no draft.", statusCode: 502);
        var next = ticket.Advance("Needs review", "Draft generated") with { Analysis = analysis, Reply = null };
        return await store.Save(next, ticket.Version, ct) ? Results.Ok(next) : Stale();
    }
    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
    {
        return Results.Problem("The AI service timed out.", statusCode: 504);
    }
    catch (Exception ex) when (ex is HttpRequestException or JsonException)
    {
        return Results.Problem("The AI service is unavailable.", statusCode: 502);
    }
});
app.MapPost("/api/tickets/{id:guid}/review", async (Guid id, Review input, TicketStore store, CancellationToken ct) =>
{
    var ticket = await store.Get(id, ct);
    if (ticket is null) return Results.NotFound();
    if (input.Version != ticket.Version) return Stale();
    var reply = input.Reply?.Trim() ?? "";
    var note = input.Note?.Trim() ?? "";
    if (reply.Length > 5000 || note.Length > 1000)
        return Results.BadRequest(new { error = "Reply or note is too long." });
    Ticket? next = input.Action switch
    {
        "approve" when ticket.Status == "Needs review" && reply.Length > 0 =>
            ticket.Advance("Approved", "Reply approved", note) with { Reply = reply },
        "reject" when ticket.Status == "Needs review" =>
            ticket.Advance("Open", "Draft rejected", note) with { Analysis = null, Reply = null },
        "escalate" when (ticket.Status is "Open" or "Needs review" or "Approved") && note.Length > 0 =>
            ticket.Advance("Escalated", "Escalated", note),
        "resolve" when (ticket.Status is "Approved" or "Escalated") && note.Length > 0 =>
            ticket.Advance("Resolved", "Resolved", note) with { Resolution = note },
        _ => null
    };
    if (next is null) return Results.BadRequest(new { error = "Action is not valid for this status or a reply/note is missing." });
    return await store.Save(next, ticket.Version, ct) ? Results.Ok(next) : Stale();
});
app.Run();

static IResult Stale() => Results.Conflict(new { error = "This ticket changed. Refresh it before trying again." });

record NewTicket(string? Subject, string? Description);
record Review(string? Action, string? Reply, string? Note, int? Version);
record Source(string Id, string Title, string Text);
record Analysis(string Category, string Priority, string Draft, string Mode, Source[] Sources);
record HistoryEvent(string Event, string? Note, DateTimeOffset At);
record Ticket(Guid Id, string Subject, string Description, string Status, int Version,
    Analysis? Analysis, string? Reply, string? Resolution, DateTimeOffset CreatedAt, HistoryEvent[] History)
{
    public Ticket Advance(string status, string description, string? note = null) => this with
    {
        Status = status, Version = Version + 1,
        History = [.. History, new(description, string.IsNullOrWhiteSpace(note) ? null : note, DateTimeOffset.UtcNow)]
    };
}

sealed class TicketStore(NpgsqlDataSource database)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public async Task Initialize()
    {
        await using var cmd = database.CreateCommand("""
            CREATE TABLE IF NOT EXISTS tickets (
                id uuid PRIMARY KEY, created_at timestamptz NOT NULL, version integer NOT NULL, payload jsonb NOT NULL
            )
            """);
        await cmd.ExecuteNonQueryAsync();
    }
    public async Task<Ticket[]> All(CancellationToken ct)
    {
        await using var cmd = database.CreateCommand("SELECT payload FROM tickets ORDER BY created_at DESC LIMIT 200");
        await using var rows = await cmd.ExecuteReaderAsync(ct);
        var tickets = new List<Ticket>();
        while (await rows.ReadAsync(ct)) tickets.Add(JsonSerializer.Deserialize<Ticket>(rows.GetString(0), Json)!);
        return tickets.ToArray();
    }
    public async Task<Ticket?> Get(Guid id, CancellationToken ct)
    {
        await using var cmd = database.CreateCommand("SELECT payload FROM tickets WHERE id=@id");
        cmd.Parameters.AddWithValue("id", id);
        return await cmd.ExecuteScalarAsync(ct) is string value ? JsonSerializer.Deserialize<Ticket>(value, Json) : null;
    }
    public async Task<bool> Save(Ticket ticket, int? expectedVersion, CancellationToken ct)
    {
        await using var cmd = database.CreateCommand(expectedVersion is null
            ? "INSERT INTO tickets (id,created_at,version,payload) VALUES (@id,@created,@version,@payload)"
            : "UPDATE tickets SET version=@version,payload=@payload WHERE id=@id AND version=@expected");
        cmd.Parameters.AddWithValue("id", ticket.Id);
        cmd.Parameters.AddWithValue("version", ticket.Version);
        cmd.Parameters.AddWithValue("payload", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(ticket, Json));
        if (expectedVersion is int version) cmd.Parameters.AddWithValue("expected", version);
        else cmd.Parameters.AddWithValue("created", ticket.CreatedAt);
        return await cmd.ExecuteNonQueryAsync(ct) == 1;
    }
}
