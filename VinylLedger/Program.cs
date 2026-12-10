using System.Net;
using System.Text.Json;

var builder = WebApplication.CreateBuilder(args);
var privateMode = PrivateAccessSettings.From(builder.Configuration);
if (privateMode is not null)
    builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, privateMode.Port));
using var accessClient = privateMode is null ? null : CloudflareAccessValidator.NewClient();
var access = privateMode is null ? null : new CloudflareAccessValidator(privateMode, accessClient!);
var directory = builder.Configuration["Vinyl:DataDir"] ??
    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CrateIndex");
var store = new CrateStore(directory);
var app = builder.Build();

app.Use(async (context, next) =>
{
    var request = context.Request;
    var host = request.Host.Host.Trim('[', ']');
    var localHost = host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
        (IPAddress.TryParse(host, out var hostAddress) && IPAddress.IsLoopback(hostAddress));
    var expectedOrigin = privateMode is null ? $"{request.Scheme}://{request.Host}" : $"https://{privateMode.PublicHost}";
    var hasOrigin = request.Headers.TryGetValue("Origin", out var origin);
    var sameOrigin = (!hasOrigin && privateMode is null) ||
        (hasOrigin && string.Equals(origin, expectedOrigin, StringComparison.OrdinalIgnoreCase));
    var readOnly = HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method);

    if (privateMode is not null)
        context.Response.OnStarting(() => { context.Response.Headers.CacheControl = "private, no-store"; return Task.CompletedTask; });

    if (context.Connection.RemoteIpAddress is not { } address || !IPAddress.IsLoopback(address) ||
        !(privateMode is null ? localHost :
            string.Equals(request.Host.Value, privateMode.PublicHost, StringComparison.OrdinalIgnoreCase)) ||
        (!readOnly && (!sameOrigin || request.Headers["X-Crate-Index"] != "1")))
    {
        context.Response.StatusCode = 403;
        return;
    }
    if (access is not null &&
        (!request.Headers.TryGetValue("Cf-Access-Jwt-Assertion", out var tokens) || tokens.Count != 1
            || !await access.IsAllowed(tokens[0], context.RequestAborted)))
    {
        context.Response.StatusCode = 401;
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
var albums = WishlistPicker.Map(app);
var wishlistArt = new WishlistImages(directory);
WishlistBackfill.Map(app, store, wishlistArt);
app.MapGet("/api/records", () => store.Read().Select(row => row with
    { HasAlbumCover = wishlistArt.Exists(row.Id), IsDemo = Demo.IsExample(row) }));
app.MapGet("/api/records/{id:guid}/cover", (Guid id) =>
{
    if (!store.Read().Any(row => row.Id == id)) return Results.NotFound();
    var bytes = wishlistArt.Read(id);
    return bytes is not null && CollectionCovers.TypeOf(bytes) is { } type
        ? Results.File(bytes, type) : Results.NotFound();
});
app.MapPost("/api/demo", () => store.Mutate(rows =>
{
    if (rows.Count != 0) return (false, Results.Conflict(new { message = "Die Wunschliste ist nicht leer." }));
    rows.AddRange(Demo.Sample());
    return (true, Results.Ok());
}));
app.MapPost("/api/records", async (RecordInput input, CancellationToken cancellation) =>
{
    if (input.Error() is { } error) return Bad(error);
    var row = input.Materialize(Guid.NewGuid(), []);
    byte[]? image = null;
    if (input.AlbumPick is { } reference)
    {
        if (albums.Find(reference) is not { } hit)
            return Bad("Die Albumauswahl ist abgelaufen. Bitte suche das Album erneut oder speichere es ohne Online-Auswahl.");
        if (hit.Album.Title != row.Title || hit.Album.Artist != row.Artist)
            return Bad("Titel oder Artist wurden seit der Albumauswahl geändert. Wähle das Album erneut oder speichere manuell.");
        image = await albums.Preview(hit, cancellation);
        row = row with { AlbumYear = hit.Album.Year, AlbumEntity = hit.Album.Entity };
    }
    if (image is not null) wishlistArt.Save(row.Id, image);
    try
    {
        return store.Mutate(rows =>
        {
            rows.Add(row);
            return (true, Results.Created($"/api/records/{row.Id}", row with { HasAlbumCover = image is not null }));
        });
    }
    catch
    {
        if (image is not null) wishlistArt.Delete(row.Id);
        throw;
    }
});
app.MapPut("/api/records/{id:guid}", (Guid id, RecordInput input) =>
{
    if (input.Error() is { } error) return Bad(error);
    var discardCover = false;
    var result = EditRecord(id, row =>
    {
        var changed = input.Materialize(row.Id, row.Offers);
        discardCover = changed.Title != row.Title || changed.Artist != row.Artist;
        return (discardCover ? changed : changed with { AlbumYear = row.AlbumYear, AlbumEntity = row.AlbumEntity, IsDemo = Demo.IsExample(row) }, Results.NoContent());
    });
    if (discardCover) wishlistArt.Delete(id);
    return result;
});
app.MapDelete("/api/records/{id:guid}", (Guid id) =>
{
    var removed = false;
    var result = store.Mutate(rows =>
    {
        removed = rows.RemoveAll(row => row.Id == id) != 0;
        return removed ? (true, Results.NoContent()) : (false, Results.NotFound());
    });
    if (removed) wishlistArt.Delete(id);
    return result;
});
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
app.MapCollection(directory, albums);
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

    public RecordRow? Get(Guid id) { lock (gate) return rows.Find(row => row.Id == id); }

    public bool SaveIfCurrent(RecordRow expected, Func<bool> save)
    {
        lock (gate)
        {
            var current = rows.Find(row => row.Id == expected.Id);
            return current is not null && current.Title == expected.Title &&
                current.Artist == expected.Artist && save();
        }
    }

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
