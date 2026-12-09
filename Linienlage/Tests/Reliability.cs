using System.Net;
using Linienlage.Core;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

public sealed class Reliability
{
    private static readonly DateTimeOffset Now=new(2026,12,10,8,0,0,TimeSpan.Zero);
    private const string Sample="""
    {"message":{"messageCode":1},"data":{"trafficInfoCategories":[{"id":7,"name":"aufzugsinfo"}],
    "trafficInfos":[{"name":"a1","title":"Aufzug","description":"Mittelbahnsteig","refTrafficInfoCategoryId":7,
    "relatedLines":["U3"],"attributes":{"station":"Rochusgasse","reason":"Wartung"}},
    {"name":"expired","title":"Alt","refTrafficInfoCategoryId":7,"relatedLines":["U3"],"time":{"end":"2026-12-10T08:30:00+0100"}}]}}
    """;
    [Fact]
    public void ParsesCurrentAlertsAndDoesNotPaintUnmentionedStops()
    {
        var alert=Assert.Single(WienerLinien.Alerts(Sample,Now));
        Assert.Equal("aufzugsinfo",alert.Category);
        Assert.True(Impact.ReferencesStation(alert,new(2,"Rochusgasse",[0,0],["U3"])));
        Assert.False(Impact.ReferencesStation(alert,new(3,"Westbahnhof",[0,0],["U3"])));
        Assert.True(Impact.ReferencesLine(alert,"u3"));
        Assert.Equal("Linie gemeldet · Abschnitt offen",Impact.Status(alert,
            new(3,"Westbahnhof",[0,0],["U3"]),new(4,"Zieglergasse",[0,0],["U3"]),"U3"));
    }
    [Theory]
    [InlineData("""{"message":{"messageCode":316},"data":{"trafficInfos":[]}}""")]
    [InlineData("""{"data":{}}""")]
    public void ProviderErrorIsNotAValidEmptyFeed(string json) =>
        Assert.Throws<InvalidDataException>(()=>WienerLinien.Alerts(json,Now));
    [Fact]
    public void DistinguishesPlannedAndRealTimeAcrossTimezoneOffset()
    {
        var data="""
        {"data":{"monitors":[{"lines":[{"name":"U3","towards":"Simmering","departures":{"departure":[
          {"departureTime":{"timePlanned":"2026-12-10T09:05:00+0100"}},
          {"departureTime":{"timePlanned":"2026-12-10T09:10:00+0100","timeReal":"2026-12-10T09:12:00+0100"}}
        ]}}]}]}}
        """;
        var rows=WienerLinien.Departures(data,Now);
        Assert.Equal(2,rows.Length);
        Assert.Null(rows[0].Realtime);
        Assert.Equal(Now.AddMinutes(12),rows[1].Realtime);
    }
    [Fact]
    public async Task PersistsSuccessAndServesStaleAfterProviderFailure()
    {
        var folder=Directory.CreateTempSubdirectory("linienlage-test");
        try
        {
            var options=new DbContextOptionsBuilder<SnapshotDb>().UseSqlite("Data Source="+Path.Combine(folder.FullName,"x.db")+";Pooling=False").Options;
            var db=new Factory(options);
            await using(var first=db.CreateDbContext())await first.Database.EnsureCreatedAsync();
            var provider=new Stub();
            var clock=new Clock();
            var live=new FeedService(provider,db,clock,NullLogger<FeedService>.Instance);
            var results=await Task.WhenAll(Enumerable.Range(0,4)
                .Select(_=>live.FetchAsync("alerts","not-used",WienerLinien.Alerts,default)));
            Assert.All(results,x=>Assert.Equal("live",x.Status));
            Assert.Equal(1,provider.Count);
            var stamp=results[0].FetchedAt;
            clock.Stamp=Now.AddMinutes(1);provider.Fails=true;
            var restarted=new FeedService(provider,db,clock,NullLogger<FeedService>.Instance);
            var stale=await restarted.FetchAsync("alerts","not-used",WienerLinien.Alerts,default);
            Assert.Equal("stale",stale.Status);
            Assert.Equal(stamp,stale.FetchedAt);
            Assert.Single(stale.Items);
            clock.Stamp=Now.AddHours(7);
            Assert.Equal("unavailable",(await restarted.FetchAsync("alerts","not-used",WienerLinien.Alerts,default)).Status);
        }
        finally { SqliteConnection.ClearAllPools(); folder.Delete(true); }
    }
    private sealed class Clock:TimeProvider
    {
        public DateTimeOffset Stamp=Now;
        public override DateTimeOffset GetUtcNow()=>Stamp;
    }
    private sealed class Factory(DbContextOptions<SnapshotDb> options):IDbContextFactory<SnapshotDb>
    {
        public SnapshotDb CreateDbContext()=>new(options);
    }
    private sealed class Stub:IHttpClientFactory
    {
        public bool Fails;
        public int Count;
        public HttpClient CreateClient(string name)=>new(new Handler(this)){BaseAddress=new Uri("http://127.0.0.1/")};
        private sealed class Handler(Stub origin):HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken cancel)
            {
                Interlocked.Increment(ref origin.Count);
                return Task.FromResult(origin.Fails?new HttpResponseMessage(HttpStatusCode.ServiceUnavailable):
                    new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(Sample)});
            }
        }
    }
}
