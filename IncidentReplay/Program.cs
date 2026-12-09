var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 4_000_000);
var app = builder.Build();

app.Use(async (context, next) =>
{
    var req = context.Request;
    var host = req.Host.Host.Trim('[', ']');
    if (context.Connection.RemoteIpAddress is not { } address || !System.Net.IPAddress.IsLoopback(address) ||
        !(host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
          (System.Net.IPAddress.TryParse(host, out var hostAddress) && System.Net.IPAddress.IsLoopback(hostAddress))))
    {
        context.Response.StatusCode = 403;
        return;
    }
    if (HttpMethods.IsPost(req.Method) &&
        (!req.Headers.TryGetValue("X-Incident-Replay", out var marker) || marker != "1" ||
         (req.Headers.TryGetValue("Origin", out var origin) &&
          !string.Equals(origin, $"{req.Scheme}://{req.Host}", StringComparison.OrdinalIgnoreCase))))
    {
        context.Response.StatusCode = 403;
        return;
    }
    context.Response.Headers.ContentSecurityPolicy = "default-src 'self'; object-src 'none'; base-uri 'none'; frame-ancestors 'none'";
    context.Response.Headers.XContentTypeOptions = "nosniff";
    if (req.Path.StartsWithSegments("/api")) context.Response.Headers.CacheControl = "no-store";
    await next();
});
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapPost("/api/parse", (ImportSource? source) =>
{
    if (source is null || string.IsNullOrWhiteSpace(source.Name) || source.Name.Length > 80 ||
        string.IsNullOrWhiteSpace(source.Text) || source.Text.Length > 500_000 ||
        source.Format is not ("auto" or "jsonl" or "text"))
        return Results.BadRequest(new { message = "Quelle, Format und Text prüfen (max. 500.000 Zeichen)." });
    return Results.Ok(LogParser.Parse(source));
});
app.MapGet("/api/demo", (IWebHostEnvironment host) =>
{
    var sources = new (string Name, string Format, string File)[] {
        ("Gateway", "jsonl", "gateway.jsonl"), ("Checkout", "jsonl", "checkout.jsonl"),
        ("Worker", "text", "worker.log"), ("Database", "text", "database.log")
    };
    return sources.Select(s => LogParser.Parse(new(s.Name, s.Format,
        File.ReadAllText(Path.Combine(host.ContentRootPath, "demo", s.File))))).ToArray();
});
app.Run();
