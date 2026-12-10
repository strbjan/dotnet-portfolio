using System.Security.Cryptography;
using System.Text;
using System.Net;
using System.Text.Json;
using Linienlage.Core;
using Microsoft.EntityFrameworkCore;

var root=Path.GetFullPath(Environment.GetEnvironmentVariable("LINIENLAGE_STATIC")??"wwwroot");
var builder=WebApplication.CreateBuilder(new WebApplicationOptions{Args=args,WebRootPath=root});
var path=Path.GetFullPath(builder.Configuration["LINIENLAGE_DB"]??"data/linienlage.db");
Directory.CreateDirectory(Path.GetDirectoryName(path)!);
builder.Services.AddDbContextFactory<SnapshotDb>(options=>options.UseSqlite(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder{DataSource=path}.ToString()));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddHttpClient("wienerlinien",http=>
{
    http.BaseAddress=new Uri("https://www.wienerlinien.at/ogd_realtime/");
    http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    http.Timeout=TimeSpan.FromSeconds(6);
}).ConfigurePrimaryHttpMessageHandler(()=> new HttpClientHandler
{
    AllowAutoRedirect=false, UseCookies=false, AutomaticDecompression=DecompressionMethods.All
});
builder.Services.AddSingleton<FeedService>();
var app=builder.Build();
var desktopToken=Environment.GetEnvironmentVariable("LINIENLAGE_DESKTOP_TOKEN");
var desktopMode=!string.IsNullOrEmpty(desktopToken);
if(desktopMode)
{
    var expected=Encoding.UTF8.GetBytes(desktopToken!);
    app.Use(async (context,next)=>
    {
        if(context.Connection.RemoteIpAddress is not { } address||!IPAddress.IsLoopback(address))
        {
            context.Response.StatusCode=403;
            return;
        }
        var actual=context.Request.Headers["X-Linienlage-Session"].ToString();
        if(actual.Length==0) actual=context.Request.Cookies["LinienlageSession"]??"";
        if(actual.Length!=desktopToken!.Length||!CryptographicOperations.FixedTimeEquals(expected,Encoding.UTF8.GetBytes(actual)))
        {
            context.Response.StatusCode=401;
            return;
        }
        await next(context);
    });
    app.Use(async (context,next)=>
    {
        context.Response.Headers["Content-Security-Policy"]="default-src 'self'; base-uri 'self'; object-src 'none'; frame-src 'none'; frame-ancestors 'none'; img-src 'self' data:; style-src 'self' 'unsafe-inline'; script-src 'self' 'unsafe-inline' 'wasm-unsafe-eval'; connect-src 'self'; form-action 'none'";
        await next(context);
    });
    app.Lifetime.ApplicationStarted.Register(() =>
    {
        // The launcher owns stdin; EOF also shuts down the backend if the window crashes.
        _=Task.Run(async () =>
        {
            try { await Console.In.ReadLineAsync(app.Lifetime.ApplicationStopping); }
            catch(OperationCanceledException) { }
            finally { app.Lifetime.StopApplication(); }
        });
    });
}
await using(var scope=app.Services.CreateAsyncScope())
{
    await using var db=await scope.ServiceProvider.GetRequiredService<IDbContextFactory<SnapshotDb>>().CreateDbContextAsync();
    await db.Database.EnsureCreatedAsync();
}
var catalogue=JsonSerializer.Deserialize<Network>(
    await File.ReadAllTextAsync(Path.Combine(root,"data/network.json")),new JsonSerializerOptions(JsonSerializerDefaults.Web))
    ?? throw new InvalidDataException("GTFS snapshot missing.");
var stations=catalogue.Stations.Select(s=>s.Id).ToHashSet();
app.Use(async (ctx,next)=>
{
    ctx.Response.Headers["X-Content-Type-Options"]="nosniff";
    if(ctx.Request.Path.StartsWithSegments("/api"))ctx.Response.Headers.CacheControl="no-store";
    await next(ctx);
});
app.UseDefaultFiles();
// Blazor WASM loads fingerprinted ICU assets with Subresource Integrity.
var mime=new Microsoft.AspNetCore.StaticFiles.FileExtensionContentTypeProvider();
mime.Mappings[".dat"]="application/octet-stream";
mime.Mappings[".wasm"]="application/wasm";
app.UseStaticFiles(new StaticFileOptions { ContentTypeProvider=mime });
app.MapGet("/api/config",()=>new {live=true,desktop=desktopMode});
app.MapGet("/api/alerts",(FeedService feeds,CancellationToken cancel)=>
    feeds.FetchAsync("alerts","trafficInfoList?name=stoerunglang&name=stoerungkurz&name=aufzugsinfo",
        WienerLinien.Alerts,cancel));
app.MapGet("/api/departures/{station:int}",async (int station,FeedService feeds,CancellationToken cancel)=>
    stations.Contains(station) ? Results.Ok(await feeds.FetchAsync("dep:"+station,$"monitor?diva={station}",
        WienerLinien.Departures,cancel)) : Results.NotFound());
if(desktopMode)
{
    var preferences=new RoutePreferences(Path.Combine(Path.GetDirectoryName(path)!,"routes.json"),catalogue);
    app.MapGet("/api/desktop/routes",()=>preferences.Read());
    app.MapPut("/api/desktop/routes",async (HttpRequest request,CancellationToken cancel)=>
    {
        if(request.ContentLength is >8192 || !request.HasJsonContentType())return Results.BadRequest();
        try
        {
            var routes=await request.ReadFromJsonAsync<SavedRoute[]>(cancel);
            return routes is not null&&preferences.Save(routes)?Results.NoContent():Results.BadRequest();
        }
        catch(JsonException){return Results.BadRequest();}
    });
}
app.Run();
