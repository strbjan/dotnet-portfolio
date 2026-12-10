using System.Net;
using System.Text;
using System.Text.Json;

var builder = WebApplication.CreateBuilder(args);
var root = builder.Configuration["ApplyDesk:DataDir"] ??
    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ApplyDesk");
builder.Services.AddSingleton(new BoardStore(root));
builder.Services.AddSingleton(new InstantFit(root));
builder.Services.AddSingleton(sp => new InboxSync(root, sp.GetRequiredService<BoardStore>(),
    sp.GetRequiredService<ILogger<InboxSync>>()));
builder.Services.AddHostedService(sp => sp.GetRequiredService<InboxSync>());
builder.Services.AddSingleton(sp => new RatingSync(root, sp.GetRequiredService<BoardStore>(),
    sp.GetRequiredService<ILogger<RatingSync>>()));
builder.Services.AddHostedService(sp => sp.GetRequiredService<RatingSync>());
var app = builder.Build();

// Local, single-user app. Reject non-local hosts and cross-origin browser writes.
app.Use(async (context, next) =>
{
    var req = context.Request;
    var host = req.Host.Host.Trim('[', ']');
    if (context.Connection.RemoteIpAddress is not { } address || !IPAddress.IsLoopback(address) ||
        !(host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
          (IPAddress.TryParse(host, out var ip) && IPAddress.IsLoopback(ip))))
    {
        context.Response.StatusCode = 403;
        return;
    }
    if (!HttpMethods.IsGet(req.Method) && !HttpMethods.IsHead(req.Method) &&
        (!req.Headers.TryGetValue("X-ApplyDesk", out var marker) || marker != "1" ||
         (req.Headers.TryGetValue("Origin", out var origin) &&
          !string.Equals(origin, $"{req.Scheme}://{req.Host}", StringComparison.OrdinalIgnoreCase))))
    {
        context.Response.StatusCode = 403;
        return;
    }
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    context.Response.Headers["Content-Security-Policy"] =
        "default-src 'self'; object-src 'none'; base-uri 'none'; frame-ancestors 'none'";
    if (req.Path.StartsWithSegments("/api")) context.Response.Headers.CacheControl = "no-store";
    await next();
});
app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/api/jobs", (BoardStore store) => store.Read());
app.MapGet("/api/sync/status", (InboxSync inbox) => inbox.Read());
app.MapPost("/api/sync/check", (InboxSync inbox, CancellationToken token) => inbox.CheckAsync(token));
app.MapGet("/api/ratings/status", (RatingSync ratings) => ratings.State());
app.MapPost("/api/ratings/request", (RatingSync ratings) => ratings.QueueUnassessed());
app.MapGet("/api/ratings/profile", (InstantFit fit) => fit.Profile());
app.MapPut("/api/ratings/profile", (FitProfile profile, InstantFit fit) =>
{
    try { return Results.Ok(fit.Save(profile)); }
    catch (FitProblem e) { return Results.BadRequest(new { message = e.Message }); }
});
app.MapPost("/api/jobs/{id:guid}/analyze", async (Guid id, FitInput input, BoardStore store, InstantFit fit, CancellationToken token) =>
{
    var job = store.Read().FirstOrDefault(j => j.Id == id && j.Status == "saved");
    if (job is null) return Results.NotFound();
    if (job.Assessment?.FitStars is not null && job.Assessment.Source != "instant")
        return Results.Conflict(new { message = "Die persönliche Bewertung bleibt unverändert." });
    ListingAssessment data;
    try { data = await fit.Analyze(job, input, token); }
    catch (FitProblem e) { return Results.BadRequest(new { message = e.Message }); }
    catch (System.Text.RegularExpressions.RegexMatchTimeoutException) {
        return Results.BadRequest(new { message = "Der Inseratstext konnte nicht ausgewertet werden." });
    }
    var changed = store.Change(rows =>
    {
        var i = rows.FindIndex(j => j.Id == id && j.Status == "saved" && j.Url == job.Url && j.Location == job.Location
            && (j.Assessment?.FitStars is null || j.Assessment.Source == "instant"));
        if (i < 0) return false;
        rows[i] = rows[i] with { Assessment = data };
        return true;
    });
    return changed ? Results.Ok(data) : Results.Conflict(new { message = "Die Stelle wurde inzwischen geändert. Bitte neu laden." });
});
app.MapPost("/api/jobs", (JobInput input, BoardStore store) =>
{
    if (Rules.Validate(input) is { } problem) return Results.ValidationProblem(problem);
    var now = DateTimeOffset.UtcNow;
    var job = Rules.Make(input, Guid.NewGuid(), [new(null, input.Status!, now)], now);
    store.Change(rows => { rows.Add(job); return true; });
    return Results.Created($"/api/jobs/{job.Id}", job);
});
app.MapGet("/api/jobs/{id:guid}", (Guid id, BoardStore store) =>
    store.Read().FirstOrDefault(j => j.Id == id) is { } found ? Results.Ok(found) : Results.NotFound());
app.MapPut("/api/jobs/{id:guid}", (Guid id, JobInput input, BoardStore store) =>
{
    if (Rules.Validate(input) is { } problem) return Results.ValidationProblem(problem);
    Job? saved = null;
    store.Change(rows =>
    {
        var index = rows.FindIndex(j => j.Id == id);
        if (index < 0) return false;
        var old = rows[index];
        var now = DateTimeOffset.UtcNow;
        var history = old.Status == input.Status ? old.History :
            old.History.Append(new(old.Status, input.Status!, now)).ToArray();
        rows[index] = saved = Rules.Make(input, id, history, now) with {
            ImportSource = old.ImportSource, DiscoveredAt = old.DiscoveredAt, Assessment = old.Assessment
        };
        return true;
    });
    return saved is null ? Results.NotFound() : Results.Ok(saved);
});
app.MapPost("/api/jobs/{id:guid}/applied", (Guid id, BoardStore store) =>
{
    Job? found = null;
    store.Change(rows =>
    {
        var index = rows.FindIndex(j => j.Id == id);
        if (index < 0) return false;
        found = rows[index];
        if (!Rules.CanMarkApplied(found)) return false;
        var now = DateTimeOffset.UtcNow;
        rows[index] = found = Rules.AsApplied(found, now, now);
        return true;
    });
    return found is null ? Results.NotFound() : found.Status == "applied" ? Results.Ok(found) :
        Results.Conflict(new { message = "Diese Stelle wurde bereits bearbeitet. Bitte den aktuellen Status prüfen." });
});
app.MapDelete("/api/jobs/{id:guid}", (Guid id, BoardStore store) =>
    store.Change(rows => rows.RemoveAll(j => j.Id == id) > 0) ? Results.NoContent() : Results.NotFound());
app.MapPost("/api/demo", (BoardStore store) =>
    store.Change(rows =>
    {
        if (rows.Count != 0) return false;
        rows.AddRange(Rules.Demo(DateOnly.FromDateTime(DateTime.Today)));
        return true;
    }) ? Results.Ok() : Results.Conflict(new { message = "Das Board enthält schon Einträge." }));
app.MapGet("/api/export.csv", (BoardStore store) =>
    Results.File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(Rules.Csv(store.Read()))).ToArray(),
        "text/csv; charset=utf-8", "applydesk-export.csv"));
app.Run();
