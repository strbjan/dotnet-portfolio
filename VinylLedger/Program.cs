using System.Net;
using System.Text.Json;

var builder = WebApplication.CreateBuilder(args);
var directory = builder.Configuration["Vinyl:DataDir"] ??
    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CrateIndex");
var store = new CrateStore(directory);
var app = builder.Build();

app.Use(async (context, next) =>
{
    var request = context.Request;
    var host = request.Host.Host.Trim('[', ']');
    var sameOrigin = !request.Headers.TryGetValue("Origin", out var origin) ||
        string.Equals(origin, $"{request.Scheme}://{request.Host}", StringComparison.OrdinalIgnoreCase);
    if (context.Connection.RemoteIpAddress is not { } address || !IPAddress.IsLoopback(address) ||
        !(host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
          (IPAddress.TryParse(host, out var hostAddress) && IPAddress.IsLoopback(hostAddress))) ||
        (!HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method) &&
         (!sameOrigin || request.Headers["X-Crate-Index"] != "1")))
    {
        context.Response.StatusCode = 403;
        return;
    }
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    context.Response.Headers["Content-Security-Policy"] =
        "default-src 'self'; object-src 'none'; base-uri 'none'; frame-ancestors 'none'";
    if (request.Path.StartsWithSegments("/api")) context.Response.Headers.CacheControl = "no-store";
    await next();
});

app.UseDefaultFiles();
app.UseStaticFiles();
app.MapGet("/api/records", () => store.Read());
app.MapPost("/api/demo", () => store.Mutate(rows =>
{
    if (rows.Count != 0) return (false, Results.Conflict(new { message = "Die Wunschliste ist nicht leer." }));
    rows.AddRange(Demo.Sample());
    return (true, Results.Ok());
}));
app.MapPost("/api/records", (RecordInput input) =>
{
    if (input.Error() is { } error) return Bad(error);
    var row = input.Materialize(Guid.NewGuid(), []);
    return store.Mutate(rows =>
    {
        rows.Add(row);
        return (true, Results.Created($"/api/records/{row.Id}", row));
    });
});
app.MapPut("/api/records/{id:guid}", (Guid id, RecordInput input) =>
{
    if (input.Error() is { } error) return Bad(error);
    return EditRecord(id, row => (input.Materialize(row.Id, row.Offers), Results.NoContent()));
});
app.MapDelete("/api/records/{id:guid}", (Guid id) => store.Mutate(rows =>
    rows.RemoveAll(row => row.Id == id) != 0 ? (true, Results.NoContent()) : (false, Results.NotFound())));
app.MapPost("/api/records/{id:guid}/offers", (Guid id, OfferInput input) =>
{
    if (input.Error() is { } error) return Bad(error);
    var offer = input.Materialize(Guid.NewGuid());
    return EditRecord(id, row => (row with { Offers = [.. row.Offers, offer] }, Results.Ok(offer)));
});
app.MapPut("/api/records/{id:guid}/offers/{offerId:guid}", (Guid id, Guid offerId, OfferInput input) =>
{
    if (input.Error() is { } error) return Bad(error);
    return EditRecord(id, row => row.Offers.Any(offer => offer.Id == offerId)
        ? (row with { Offers = row.Offers.Select(offer => offer.Id == offerId ? input.Materialize(offerId) : offer).ToArray() }, Results.NoContent())
        : (null, Results.NotFound()));
});
app.MapDelete("/api/records/{id:guid}/offers/{offerId:guid}", (Guid id, Guid offerId) =>
    EditRecord(id, row => row.Offers.Any(offer => offer.Id == offerId)
        ? (row with { Offers = row.Offers.Where(offer => offer.Id != offerId).ToArray() }, Results.NoContent())
        : (null, Results.NotFound())));
app.MapCollection(directory);
app.Run();

IResult EditRecord(Guid id, Func<RecordRow, (RecordRow? Row, IResult Result)> edit) => store.Mutate(rows =>
{
    var index = rows.FindIndex(row => row.Id == id);
    if (index == -1) return (false, Results.NotFound());
    var (updated, result) = edit(rows[index]);
    if (updated is null) return (false, result);
    rows[index] = updated;
    return (true, result);
});

static IResult Bad(string message) => Results.BadRequest(new { message });

sealed class CrateStore
{
    private readonly string path;
    private readonly object gate = new();
    private List<RecordRow> rows;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public CrateStore(string directory)
    {
        Directory.CreateDirectory(directory);
        path = Path.Combine(directory, "crate.json");
        rows = File.Exists(path) ? JsonSerializer.Deserialize<List<RecordRow>>(File.ReadAllText(path), Json)
            ?? throw new InvalidDataException("crate.json contains no list.") : [];
    }

    public RecordRow[] Read() { lock (gate) return [.. rows]; }

    public IResult Mutate(Func<List<RecordRow>, (bool Save, IResult Result)> action)
    {
        lock (gate)
        {
            var next = new List<RecordRow>(rows);
            var (save, result) = action(next);
            if (!save) return result;
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, JsonSerializer.Serialize(next, Json));
                File.Move(temporary, path, overwrite: true);
                rows = next;
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
            return result;
        }
    }
}
