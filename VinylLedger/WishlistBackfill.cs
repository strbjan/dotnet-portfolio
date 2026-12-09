sealed class WishlistBackfill(CrateStore store, WishlistImages images, CoverResolver resolver)
{
    private readonly SemaphoreSlim one = new(1, 1);
    private readonly Dictionary<(Guid Id, string Title, string Artist), (string Status, DateTimeOffset Expires)> negative = [];
    private DateTimeOffset nextStart;

    internal static void Map(WebApplication app, CrateStore store, WishlistImages images)
    {
        var client = CoverResolver.NewClient();
        app.Lifetime.ApplicationStopped.Register(client.Dispose);
        var service = new WishlistBackfill(store, images, new(client));
        app.MapPost("/api/records/{id:guid}/cover/resolve", service.Resolve);
    }

    private async Task<IResult> Resolve(Guid id, CancellationToken cancellation)
    {
        static IResult Reply(string status) => Results.Ok(new { status });
        if (store.Get(id) is not { } entry) return Results.NotFound();
        if (Demo.IsExample(entry)) return Reply("demo");
        if (images.Exists(id)) return Reply("cached");
        if (!await one.WaitAsync(TimeSpan.FromSeconds(2), cancellation)) return Reply("busy");
        try
        {
            if (images.Exists(id)) return Reply("cached");
            var key = (id, entry.Title, entry.Artist);
            if (negative.TryGetValue(key, out var item) && item.Expires > DateTimeOffset.UtcNow)
                return Reply(item.Status);
            var delay = nextStart - DateTimeOffset.UtcNow;
            if (delay > TimeSpan.Zero) await Task.Delay(delay, cancellation);

            var result = await resolver.Resolve(entry.Title, entry.Artist, cancellation, useAlternateCover: true);
            cancellation.ThrowIfCancellationRequested();
            if (result.Image is { } image)
            {
                var saved = store.SaveIfCurrent(entry, () => images.Save(id, image, overwrite: false));
                if (saved) return Reply("found");
                return Reply(images.Exists(id) ? "cached" : "changed");
            }
            if (result.Status is "unmatched" or "ambiguous" or "unavailable")
            {
                if (negative.Count >= 256) negative.Clear();
                negative[key] = (result.Status, DateTimeOffset.UtcNow.AddHours(6));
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
