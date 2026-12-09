using System.Collections.Concurrent;
using System.Text.Json;
using Linienlage.Core;
using Microsoft.EntityFrameworkCore;

public sealed class SnapshotRow
{
    public string Key {get;set;}="";
    public DateTimeOffset Fetched {get;set;}
    public string Data {get;set;}="";
}

public sealed class SnapshotDb(DbContextOptions<SnapshotDb> options):DbContext(options)
{
    public DbSet<SnapshotRow> Snapshots=>Set<SnapshotRow>();
    protected override void OnModelCreating(ModelBuilder builder)=>builder.Entity<SnapshotRow>().HasKey(r=>r.Key);
}

public sealed class FeedService(IHttpClientFactory clients,IDbContextFactory<SnapshotDb> dbs,TimeProvider clock,ILogger<FeedService> logger)
{
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    private readonly ConcurrentDictionary<string,SemaphoreSlim> locks=new();
    private readonly ConcurrentDictionary<string,DateTimeOffset> cooldown=new();
    private readonly SemaphoreSlim upstream=new(1,1);
    private DateTimeOffset nextProviderRequest=DateTimeOffset.MinValue;

    public async Task<Feed<T>> FetchAsync<T>(string key,string route,Func<string,DateTimeOffset,T[]> parse,CancellationToken cancel)
    {
        var gate=locks.GetOrAdd(key,_=>new(1,1));
        await gate.WaitAsync(cancel);
        try
        {
            await using var db=await dbs.CreateDbContextAsync(cancel);
            var prior=await db.Snapshots.FindAsync([key],cancel);
            var now=clock.GetUtcNow();
            Feed<T> FromCache(bool stale) =>
                prior is not null&&(key=="alerts"?now-prior.Fetched<TimeSpan.FromHours(6):now-prior.Fetched<TimeSpan.FromMinutes(8))
                    ? new(stale?"stale":"live",prior.Fetched,JsonSerializer.Deserialize<T[]>(prior.Data,Json)??[],
                        stale?"Letzter Abruf fehlgeschlagen oder pausiert. Das ist kein Echtzeitstand.":null)
                    : new("unavailable",null,[],"Aktuell kein verwertbarer Stand vom Datenanbieter.");
            if(prior is not null&&now-prior.Fetched<TimeSpan.FromSeconds(35))return FromCache(false);
            if(cooldown.TryGetValue(key,out var retry)&&retry>now)return FromCache(true);
            if(!await upstream.WaitAsync(0,cancel))return FromCache(true);
            try
            {
                if(now<nextProviderRequest)
                    return FromCache(true) with {Note="Der Datenanbieter wird geschont. Bitte warte kurz und aktualisiere erneut."};
                // Separate feed and monitor requests may share this short spacing; each exact
                // station/category request is cached for 35 seconds (provider minimum: 15).
                nextProviderRequest=now.AddSeconds(1);
                using var client=clients.CreateClient("wienerlinien");
                using var response=await client.GetAsync(route,HttpCompletionOption.ResponseHeadersRead,cancel);
                response.EnsureSuccessStatusCode();
                if(response.Content.Headers.ContentLength>2_000_000)throw new InvalidDataException("Feed zu groß.");
                await using var incoming=await response.Content.ReadAsStreamAsync(cancel);
                using var memory=new MemoryStream();
                var chunk=new byte[8192];
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);
                timeout.CancelAfter(TimeSpan.FromSeconds(6));
                for(int n;(n=await incoming.ReadAsync(chunk,timeout.Token))>0;)
                {
                    if(memory.Length+n>2_000_000)throw new InvalidDataException("Feed zu groß.");
                    memory.Write(chunk,0,n);
                }
                var values=parse(System.Text.Encoding.UTF8.GetString(memory.ToArray()),now);
                if(prior is null){prior=new SnapshotRow{Key=key};db.Snapshots.Add(prior);}
                prior.Fetched=clock.GetUtcNow();prior.Data=JsonSerializer.Serialize(values,Json);
                await db.SaveChangesAsync(cancel);
                return new("live",prior.Fetched,values);
            }
            catch(Exception e) when(!cancel.IsCancellationRequested && e is HttpRequestException or JsonException or InvalidDataException or OperationCanceledException)
            {
                cooldown[key]=now.AddSeconds(30);
                logger.LogWarning("Wiener Linien Abruf fehlgeschlagen ({Feed}, {Kind}).",key,e.GetType().Name);
                return FromCache(true);
            }
            finally{upstream.Release();}
        }
        finally{gate.Release();}
    }
}
