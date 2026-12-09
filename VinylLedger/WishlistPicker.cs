using System.Collections.Concurrent;
using System.Text.Json;

sealed record AlbumQuery(string? Title);

sealed class WishlistPicker(CoverResolver resolver)
{
    internal sealed class Hit(AlbumCandidate album)
    {
        internal readonly AlbumCandidate Album = album;
        internal readonly DateTimeOffset Expires = DateTimeOffset.UtcNow.AddMinutes(25);
        internal readonly SemaphoreSlim Gate = new(1, 1);
        internal byte[]? Image;
        internal bool Loaded;
    }

    private readonly ConcurrentDictionary<Guid, Hit> hits = new();
    private readonly SemaphoreSlim searching = new(1, 1);
    private readonly SemaphoreSlim downloading = new(2, 2);

    internal static WishlistPicker Map(WebApplication app)
    {
        var client = CoverResolver.NewClient();
        app.Lifetime.ApplicationStopped.Register(client.Dispose);
        var picker = new WishlistPicker(new(client));
        app.MapPost("/api/wishlist-albums/search", picker.Search);
        app.MapGet("/api/wishlist-albums/{token:guid}/cover", async (Guid token, CancellationToken cancellation) =>
        {
            if (picker.Find(token) is not { } hit) return Results.NotFound();
            var bytes = await picker.Preview(hit, cancellation);
            return bytes is not null && CollectionCovers.TypeOf(bytes) is { } type
                ? Results.File(bytes, type) : Results.NotFound();
        });
        return picker;
    }

    internal Hit? Find(Guid token) =>
        hits.TryGetValue(token, out var hit) && hit.Expires > DateTimeOffset.UtcNow ? hit : null;

    private async Task<IResult> Search(AlbumQuery input, CancellationToken cancellation)
    {
        var title = input.Title?.Trim();
        if (title is null || title.Length is < 2 or > 90)
            return Results.BadRequest(new { message = "Gib einen Albumtitel mit 2 bis 90 Zeichen ein." });
        if (!await searching.WaitAsync(0, cancellation))
            return Results.Conflict(new { message = "Eine Albumsuche läuft bereits." });
        try
        {
            var albums = await resolver.FindAlbums(title, cancellation);
            foreach (var item in hits.Where(x => x.Value.Expires <= DateTimeOffset.UtcNow))
                hits.TryRemove(item.Key, out _);
            foreach (var item in hits.OrderBy(x => x.Value.Expires).Take(Math.Max(0, hits.Count + albums.Length - 48)))
                hits.TryRemove(item.Key, out _);
            var results = albums.Select(album =>
            {
                var token = Guid.NewGuid();
                hits[token] = new Hit(album);
                return new { token, album.Title, album.Artist, album.Year, preview = album.Group is not null };
            }).ToArray();
            return Results.Ok(results);
        }
        catch (Exception error) when (!cancellation.IsCancellationRequested &&
            error is HttpRequestException or IOException or JsonException or OperationCanceledException)
        {
            return Results.Json(new { message = "Die Albumsuche ist gerade nicht erreichbar. Du kannst die Platte auch von Hand eintragen." },
                statusCode: 503);
        }
        finally { searching.Release(); }
    }

    internal async Task<byte[]?> Preview(Hit hit, CancellationToken cancellation)
    {
        if (hit.Album.Group is not { } group) return null;
        await hit.Gate.WaitAsync(cancellation);
        try
        {
            if (hit.Loaded) return hit.Image;
            await downloading.WaitAsync(cancellation);
            try
            {
                hit.Image = await resolver.Preview(group, cancellation);
                hit.Loaded = true;
            }
            catch (Exception error) when (!cancellation.IsCancellationRequested &&
                error is HttpRequestException or IOException or OperationCanceledException)
            {
                // A temporary provider failure leaves a placeholder without blocking the wishlist.
                hit.Loaded = true;
            }
            finally { downloading.Release(); }
            return hit.Image;
        }
        finally { hit.Gate.Release(); }
    }
}

sealed class WishlistImages(string directory)
{
    private readonly string root = Path.Combine(directory, "wishlist-covers");
    private readonly object gate = new();

    internal bool Exists(Guid id) { lock (gate) return File.Exists(PathFor(id)); }
    internal byte[]? Read(Guid id)
    {
        lock (gate)
        {
            var path = PathFor(id);
            return File.Exists(path) && new FileInfo(path).Length <= CollectionCovers.MaximumBytes
                ? File.ReadAllBytes(path) : null;
        }
    }

    internal bool Save(Guid id, byte[] bytes, bool overwrite = true)
    {
        if (bytes.Length > CollectionCovers.MaximumBytes || CollectionCovers.TypeOf(bytes) is null)
            throw new InvalidDataException("Invalid wishlist cover.");
        lock (gate)
        {
            Directory.CreateDirectory(root);
            var path = PathFor(id);
            if (!overwrite && File.Exists(path)) return false;
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try { File.WriteAllBytes(temporary, bytes); File.Move(temporary, path, overwrite: true); }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
            return true;
        }
    }
    internal void Delete(Guid id) { lock (gate) { if (Directory.Exists(root)) File.Delete(PathFor(id)); } }

    private string PathFor(Guid id) => Path.Combine(root, id.ToString("N") + ".cover");
}
