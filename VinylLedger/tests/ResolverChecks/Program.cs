using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

const string Group = "c942da10-c365-4404-a65f-2a19497749c9";
const string Alternative = "8216d5aa-51ce-4776-8527-6379e121d223";
const string PublicUrl = "https://ia801.archive.org/download/fictional-fixture/front.png";
var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAusB9Y9Zb3sAAAAASUVORK5CYII=");

await Check("found", artist: "Cafe Cut (2)");
await Check("found", artist: "Café Cut", title: "Café Cut – Archive Sessions");
await Check("unmatched", artist: "Completely Different Artist");
await Check("unmatched", artist: "Café Cut", type: "Q134556");
await Check("unmatched", artist: "Café Cut", groups: ["not-a-uuid"]);
await Check("ambiguous", artist: "Café Cut", groups: [Group, Alternative]);
await Check("provider-error", artist: "Café Cut", redirect: "https://archive.org.other.invalid/download/fixture");
await Check("provider-error", artist: "Café Cut", redirect: "https://archive.org@other.invalid/download/fixture");
await Check("provider-error", artist: "Café Cut", redirect: "http://archive.org/download/fixture");
await Check("provider-error", artist: "Café Cut", redirect: "https://archive.org:444/download/fixture");
await Check("unavailable", artist: "Café Cut", mime: "image/svg+xml");
await Check("unavailable", artist: "Café Cut", mime: "image/jpeg");
await Check("unavailable", artist: "Café Cut", missing: true);
await Check("provider-error", artist: "Café Cut", oversized: true);
await CheckPicker();
await CheckVerifiedCoverFallback();
Console.WriteLine("Cover resolver checks passed (identity, privacy, redirect allowlist, response validation).");

async Task Check(string expected, string artist, string title = "Archive Sessions", string type = "Q208569",
    string[]? groups = null, string redirect = PublicUrl, string mime = "image/png", bool missing = false, bool oversized = false)
{
    var archiveCalls = 0;
    var requestCount = 0;
    using var handler = new FixtureHandler(uri =>
    {
        requestCount++;
        if (uri.Host == "www.wikidata.org")
        {
            Assert(uri.AbsolutePath == "/w/api.php", uri.ToString());
            var query = Uri.UnescapeDataString(uri.Query);
            Assert(!query.Contains("Café Cut") && !query.Contains("Different Artist"), "Artist or private data entered the query.");
            if (query.Contains("wbsearchentities"))
            {
                Assert(query.Contains("search=Archive Sessions"), "Title qualifier not removed.");
                if (oversized)
                {
                    var tooLarge = Json(new { success = 1, data = "example" });
                    tooLarge.Content.Headers.ContentLength = 12_000_000;
                    return tooLarge;
                }
                return Json(new { success = 1, search = new[] { new { id = "Q10" } } });
            }
            if (query.Contains("ids=Q10"))
                return Json(new
                {
                    success = 1,
                    entities = new Dictionary<string, object>
                    {
                        ["Q10"] = new { id = "Q10", labels = Named("Archive Sessions (album)"),
                            claims = new Dictionary<string, object>
                            {
                                ["P31"] = new[] { Claim(new { id = type }) },
                                ["P175"] = new[] { Claim(new { id = "Q12" }) },
                                ["P436"] = (groups ?? [Group]).Select(Claim).ToArray()
                            } }
                    }
                });
            Assert(query.Contains("ids=Q12"), "Unexpected artist inquiry.");
            return Json(new { success = 1, entities = new Dictionary<string, object>
                { ["Q12"] = new { id = "Q12", labels = Named("Café Cut") } } });
        }
        archiveCalls++;
        if (uri.Host == "coverartarchive.org")
        {
            Assert(uri.AbsolutePath == $"/release-group/{Group}/front-250", "Unverified release ID leaked.");
            if (missing) return new HttpResponseMessage(HttpStatusCode.NotFound);
            return new HttpResponseMessage(HttpStatusCode.TemporaryRedirect) { Headers = { Location = new Uri(redirect) } };
        }
        Assert(uri.ToString() == PublicUrl, "An untrusted redirect was followed.");
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(png) };
        response.Content.Headers.ContentType = new MediaTypeHeaderValue(mime);
        return response;
    });
    using var http = new HttpClient(handler);
    var result = await new CoverResolver(http).Resolve(title, artist, CancellationToken.None);
    Assert(result.Status == expected, $"Expected {expected}, got {result.Status}");
    if (expected is "unmatched" or "ambiguous") Assert(archiveCalls == 0, "Inexact album queried archive.");
    if (expected == "found") Assert(result.Image?.SequenceEqual(png) == true && archiveCalls == 2, "Valid cover not returned.");
    if (redirect != PublicUrl) Assert(archiveCalls == 1, "Followed prohibited redirect.");
    Assert(requestCount <= 5, "Unbounded provider requests.");
}

async Task CheckPicker()
{
    var providerHits = 0;
    using var handler = new FixtureHandler(uri =>
    {
        providerHits++;
        Assert(uri.Host == "www.wikidata.org", "Metadata search must not auto-fetch previews.");
        var query = Uri.UnescapeDataString(uri.Query);
        if (query.Contains("wbsearchentities"))
        {
            Assert(query.Contains("search=Modal Soul"), "Unexpected album search title.");
            return Json(new { success = 1, search = new[] { new { id = "Q10" }, new { id = "Q11" }, new { id = "Q13" } } });
        }
        if (query.Contains("ids=Q10"))
            return Json(new { success = 1, entities = new Dictionary<string, object>
            {
                ["Q10"] = Album("Q10", "Modal Soul", "Q482994", "Q12", Group),
                ["Q11"] = Album("Q11", "Modal Soul", "Q134556", "Q14", Alternative),
                ["Q13"] = Album("Q13", "Modal Soul Sessions", "Q222910", "Q14", null)
            } });
        return Json(new { success = 1, entities = new Dictionary<string, object>
        {
            ["Q12"] = new { id = "Q12", labels = Named("Nujabes") },
            ["Q14"] = new { id = "Q14", labels = Named("Fictional Performer") }
        } });
    });
    using var http = new HttpClient(handler);
    var matches = await new CoverResolver(http).FindAlbums("Modal Soul", CancellationToken.None);
    Assert(matches.Length == 2 && matches[0].Artist == "Nujabes" && matches[0].Year == 2005,
        "Expected exact album, credited artist, and verified year first.");
    Assert(matches[0].Group == Guid.Parse(Group) && matches[1].Group is null && providerHits == 3,
        "Missing cover group must stay optional; excluded singles must not show.");
}

async Task CheckVerifiedCoverFallback()
{
    var providerHits = new List<string>();
    using var handler = new FixtureHandler(uri =>
    {
        providerHits.Add(uri.AbsolutePath);
        Assert(uri.Host == "coverartarchive.org", "Fallback changed providers.");
        if (uri.AbsolutePath.StartsWith("/release-group/", StringComparison.Ordinal))
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(png) };
        response.Content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        return response;
    });
    using var http = new HttpClient(handler);
    var result = await new CoverResolver(http).Preview(Guid.Parse("bd62a5df-6643-3aef-b129-9d4e6e296022"), CancellationToken.None);
    Assert(result?.SequenceEqual(png) == true, "Verified cover fallback did not recover.");
    Assert(providerHits.Count == 2 && providerHits[1] == "/release/7bbec021-3923-485c-b322-6fc5fcee452e/front-250",
        "Fallback must use the exact MusicBrainz-verified alternate release.");
}

static object Album(string id, string title, string type, string artist, string? group) => new
{
    id, labels = Named(title),
    claims = new Dictionary<string, object>
    {
        ["P31"] = new[] { Claim(new { id = type }) },
        ["P175"] = new[] { Claim(new { id = artist }) },
        ["P436"] = group is null ? [] : new[] { Claim(group) },
        ["P577"] = new[] { Claim(new { time = "+2005-11-11T00:00:00Z", precision = 11 }) }
    }
};

static object Named(string name) => new { en = new { language = "en", value = name } };
static object Claim(object value) => new { rank = "normal", mainsnak = new { datavalue = new { value } } };
static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK)
    { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };
static void Assert(bool condition, string message) { if (!condition) throw new Exception(message); }

sealed class FixtureHandler(Func<Uri, HttpResponseMessage> respond) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.FromResult(respond(request.RequestUri ?? throw new InvalidOperationException("URL required.")));
}
