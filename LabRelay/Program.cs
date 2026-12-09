using System.Text;
using LabRelay;

var builder = WebApplication.CreateBuilder(args);
if (string.IsNullOrWhiteSpace(builder.Configuration["urls"])) builder.WebHost.UseUrls("http://127.0.0.1:5196");
builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize=FhirInput.Limit+4096);
var path = Path.GetFullPath(builder.Configuration["LABRELAY_JOURNAL"] ?? "data/journal.json");
builder.Services.AddSingleton(new Inbox(path));
var app = builder.Build();
app.Use(async (ctx,next) =>
{
    ctx.Response.Headers["X-Content-Type-Options"]="nosniff";
    ctx.Response.Headers["Referrer-Policy"]="no-referrer";
    ctx.Response.Headers["Content-Security-Policy"]="default-src 'self'; base-uri 'none'; frame-ancestors 'none'; object-src 'none'; form-action 'self'";
    if (ctx.Request.Path.StartsWithSegments("/api")) ctx.Response.Headers.CacheControl="no-store";
    await next(ctx);
});
app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/api/inbox", (Inbox inbox) => inbox.View());
app.MapGet("/api/fixtures", () => Fixtures.Scenarios);
app.MapGet("/api/fixtures/{id}", (string id) => Fixtures.Scenarios.Any(s=>s.Id==id)
    ? Results.Text(Encoding.UTF8.GetString(Fixtures.Payload(id)),"text/plain; charset=utf-8")
    : Results.NotFound());
app.MapPost("/api/fixtures/{id}", (string id, HttpRequest request, Inbox inbox) =>
    !request.HasJsonContentType() ? Results.StatusCode(415)
    : Fixtures.Scenarios.Any(s=>s.Id==id) ? Respond(inbox.Ingest(FhirInput.Parse(Fixtures.Payload(id)),id))
    : Results.NotFound());

app.MapPost("/api/reports", async (HttpRequest request, Inbox inbox, CancellationToken token) =>
{
    if (!request.HasJsonContentType() && request.ContentType?.Split(';')[0]!="application/fhir+json")
        return Results.StatusCode(415);
    if (request.ContentLength>FhirInput.Limit) return Results.StatusCode(413);
    using var body = new MemoryStream();
    var chunk = new byte[8192];
    int read;
    while ((read=await request.Body.ReadAsync(chunk,token))!=0)
    {
        if (body.Length+read>FhirInput.Limit) return Results.StatusCode(413);
        body.Write(chunk,0,read);
    }
    return Respond(inbox.Ingest(FhirInput.Parse(body.ToArray()),"api"));
});
app.MapPost("/api/demo/reset", (HttpRequest request, Inbox inbox) =>
{
    if (!request.HasJsonContentType()) return Results.StatusCode(415);
    inbox.Reset();
    return Results.NoContent();
});
app.Run();

static IResult Respond(Receipt receipt)=>Results.Json(receipt,statusCode:receipt.Outcome switch
{
    "accepted" => 201, "rejected" => 422, _ => 200
});
