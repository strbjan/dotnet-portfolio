using System.Net.Http.Json;
using System.Text;
using LabRelay;

var builder = WebApplication.CreateBuilder(args);
var practiceRole = builder.Configuration["LABRELAY_ROLE"] == "practice";
if (string.IsNullOrWhiteSpace(builder.Configuration["urls"]))
    builder.WebHost.UseUrls(practiceRole ? "http://127.0.0.1:5197" : "http://127.0.0.1:5196");
builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize=FhirInput.Limit+4096);
var path = Path.GetFullPath(builder.Configuration["LABRELAY_DB"] ?? (practiceRole?"data/practice.db":"data/lab.db"));
if(practiceRole)builder.Services.AddSingleton(new Practice(path));
else
{
    builder.Services.AddSingleton(new TransportStore(path));
    builder.Services.AddSingleton<Inbox>();
    if(!Uri.TryCreate(builder.Configuration["LABRELAY_PRACTICE_URL"]??"http://127.0.0.1:5197/",UriKind.Absolute,out var practiceUrl) ||
       practiceUrl.Scheme!="http" || practiceUrl.Host is not ("127.0.0.1" or "localhost" or "practice") ||
       practiceUrl.AbsolutePath!="/" || practiceUrl.UserInfo.Length!=0 || practiceUrl.Query.Length!=0 || practiceUrl.Fragment.Length!=0)
        throw new InvalidOperationException("Set LABRELAY_PRACTICE_URL to a local practice base URL.");
    builder.Services.AddHttpClient("practice",client=>{
        client.BaseAddress=practiceUrl;client.Timeout=TimeSpan.FromSeconds(2);
    }).ConfigurePrimaryHttpMessageHandler(()=>new HttpClientHandler{AllowAutoRedirect=false,UseProxy=false});
    builder.Services.AddHostedService<DeliveryWorker>();
}
var app = builder.Build();
app.Use(async (ctx,next) =>
{
    ctx.Response.Headers["X-Content-Type-Options"]="nosniff";
    ctx.Response.Headers["Referrer-Policy"]="no-referrer";
    ctx.Response.Headers["Content-Security-Policy"]="default-src 'self'; base-uri 'none'; frame-ancestors 'none'; object-src 'none'; form-action 'self'";
    if (ctx.Request.Path.StartsWithSegments("/api")) ctx.Response.Headers.CacheControl="no-store";
    await next(ctx);
});
if(practiceRole){Practice.Map(app);app.Run();return;}
app.MapGet("/health",()=>Results.Ok(new{service="lab"}));
app.MapGet("/api/transport",async (TransportStore store,IHttpClientFactory clients,CancellationToken token)=>{
    var lab=store.View();
    PracticeView? practice=null;
    try
    {
        using var client=clients.CreateClient("practice");
        practice=await client.GetFromJsonAsync<PracticeView>("practice/state",Db.Json,token);
    }
    catch(HttpRequestException){} catch(OperationCanceledException) when(!token.IsCancellationRequested){}
    return Results.Ok(new{lab,practice});
});
app.MapPost("/api/transport/scenarios/{batch}/{version}", (string batch,string version,HttpRequest request,Inbox inbox)=>{
    if(!request.HasJsonContentType())return Results.StatusCode(415);
    if(batch.Length!=8||!batch.All(c=>c is >= 'a' and <= 'f' or >= '0' and <= '9')||version is not ("final" or "corrected"))
        return Results.BadRequest();
    return Respond(inbox.Ingest(FhirInput.Parse(Fixtures.Payload(version,batch)),version));
});
app.MapPost("/api/transport/retry/{id}",(string id,HttpRequest request,TransportStore store)=>
    !request.HasJsonContentType()?Results.StatusCode(415):store.Expedite(id)?Results.NoContent():Results.Conflict());
app.MapPost("/api/transport/fault/{mode}",async (string mode,HttpRequest request,IHttpClientFactory clients,CancellationToken token)=>{
    if(!request.HasJsonContentType())return Results.StatusCode(415);
    if(mode is not ("online" or "offline" or "drop-next-ack" or "reject"))return Results.BadRequest();
    try
    {
        using var client=clients.CreateClient("practice");
        using var body=JsonContent.Create(new{});
        using var response=await client.PostAsync("practice/fault/"+mode,body,token);
        return Results.StatusCode((int)response.StatusCode);
    }
    catch(HttpRequestException){return Results.StatusCode(503);}
    catch(OperationCanceledException) when(!token.IsCancellationRequested){return Results.StatusCode(504);}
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
