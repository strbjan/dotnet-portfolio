sealed class AutoCovers(CollectionStore collection, CollectionCovers covers, CoverResolver resolver)
{
    private readonly SemaphoreSlim one = new(1, 1);
    private readonly Dictionary<(string Key, string Title, string Artist), (string Status, DateTimeOffset Expires)> negative = [];
    private DateTimeOffset nextStart = DateTimeOffset.MinValue;

    internal static void Map(WebApplication app, CollectionStore collection, CollectionCovers covers, string directory)
    {
        var client = new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = System.Net.DecompressionMethods.GZip |
                System.Net.DecompressionMethods.Deflate | System.Net.DecompressionMethods.Brotli
        }) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(
            "CrateIndex/1.1 (+https://github.com/strbjan/dotnet-portfolio)");
        app.Lifetime.ApplicationStopped.Register(client.Dispose);
        new CoverPreferencesStore(directory).Map(app);
        var state = new AutoCovers(collection, covers, new(client));
        app.MapPost("/api/collection/{key}/cover/resolve", state.Resolve);
    }

    private async Task<IResult> Resolve(string key, CancellationToken cancellation)
    {
        static IResult Reply(string status) => Results.Ok(new { status });
        if (collection.Get(key) is not { } entry) return Results.NotFound();
        if (covers.Exists(key)) return Reply("cached");
        if (!await one.WaitAsync(TimeSpan.FromSeconds(2), cancellation)) return Reply("busy");
        try
        {
            if (covers.Exists(key)) return Reply("cached");
            var cacheKey = (key, entry.Title, entry.Artist);
            if (negative.TryGetValue(cacheKey, out var item) && item.Expires > DateTimeOffset.UtcNow)
                return Reply(item.Status);
            var delay = nextStart - DateTimeOffset.UtcNow;
            if (delay > TimeSpan.Zero) await Task.Delay(delay, cancellation);

            var result = await resolver.Resolve(entry.Title, entry.Artist, cancellation);
            cancellation.ThrowIfCancellationRequested();
            var fresh = collection.Get(key);
            if (fresh is null) return Results.NotFound();
            if (fresh.Title != entry.Title || fresh.Artist != entry.Artist) return Reply("changed");
            if (result.Image is { } image)
            {
                var saved = covers.Save(key, image, overwrite: false);
                return Reply(saved ? "found" : "cached");
            }

            if (result.Status is "unmatched" or "ambiguous" or "unavailable")
            {
                if (negative.Count >= 256) negative.Clear();
                negative[cacheKey] = (result.Status, DateTimeOffset.UtcNow.AddHours(6));
            }
            return Reply(result.Status);
        }
        finally
        {
            nextStart = DateTimeOffset.UtcNow.AddMilliseconds(450);
            one.Release();
        }
    }
}

sealed record CoverPreferences(bool AutoAfterImport);
sealed record CoverPreferencesInput(bool? AutoAfterImport);

sealed class CoverPreferencesStore(string directory)
{
    private readonly string path = Path.Combine(directory, "cover-preferences.json");
    private readonly object gate = new();

    internal void Map(WebApplication app)
    {
        app.MapGet("/api/collection/cover-preferences", () =>
        {
            lock (gate) return Read();
        });
        app.MapPut("/api/collection/cover-preferences", (CoverPreferencesInput input) =>
        {
            if (input.AutoAfterImport is not { } allowed)
                return Results.BadRequest(new { message = "Die Auswahl wurde nicht übermittelt." });
            lock (gate)
            {
                var value = new CoverPreferences(allowed);
                var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllText(temporary, System.Text.Json.JsonSerializer.Serialize(value));
                    File.Move(temporary, path, overwrite: true);
                }
                finally
                {
                    if (File.Exists(temporary)) File.Delete(temporary);
                }
                return Results.Ok(value);
            }
        });
    }

    private CoverPreferences Read()
    {
        if (!File.Exists(path)) return new(false);
        try { return System.Text.Json.JsonSerializer.Deserialize<CoverPreferences>(File.ReadAllText(path)) ?? new(false); }
        catch (System.Text.Json.JsonException) { return new(false); }
    }
}
