using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

sealed record ManualCollectionInput(string? Artist, string? Title, string? Format,
    string? Catalog, string? PurchaseMonth, Guid? AlbumPick = null)
{
    internal string? Error()
    {
        if (string.IsNullOrWhiteSpace(Title) || Title.Length > 90) return "Titel: 1–90 Zeichen.";
        if (string.IsNullOrWhiteSpace(Artist) || Artist.Length > 90) return "Artist: 1–90 Zeichen.";
        if (Format?.Length > 120 || Catalog?.Length > 90) return "Ausgabe oder Katalognummer ist zu lang.";
        var month = PurchaseMonth?.Trim() ?? "";
        if (month.Length != 0 && (month.Length != 7 || !DateOnly.TryParseExact(month + "-01", "yyyy-MM-dd",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out _)))
            return "Kaufmonat bitte als JJJJ-MM angeben oder leer lassen.";
        return null;
    }

    internal CollectionEntry Create(int? albumYear)
    {
        var title = Title!.Trim();
        var artist = Artist!.Trim();
        var format = Format?.Trim() ?? "";
        var catalog = Catalog?.Trim() ?? "";
        var keyData = JsonSerializer.Serialize(new[] { title, artist, format, catalog }.Select(Canonical));
        var key = "manual:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(keyData)));
        return new(key, "", artist, title, "", format, catalog,
            albumYear?.ToString(CultureInfo.InvariantCulture) ?? "", "", PurchaseMonth?.Trim() ?? "");
    }

    internal bool Matches(CollectionEntry row)
    {
        if (Canonical(row.Title) != Canonical(Title) || Canonical(row.Artist) != Canonical(Artist))
            return false;
        // A known catalog number identifies the same pressing. Without one, consider equal
        // edition descriptions a duplicate; an explicit different pressing is still allowed.
        var catalog = Canonical(Catalog);
        var existingCatalog = Canonical(row.Catalog);
        if (catalog.Length != 0 && existingCatalog.Length != 0) return catalog == existingCatalog;
        var format = Canonical(Format);
        var existingFormat = Canonical(row.Format);
        return (catalog.Length == 0 || existingCatalog.Length == 0) &&
            (format.Length == 0 && catalog.Length == 0 ||
             format == existingFormat && catalog == existingCatalog);
    }

    private static string Canonical(string? value) =>
        string.Join(" ", (value ?? "").Normalize(NormalizationForm.FormKC)
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();
}

static class ManualCollection
{
    internal static void Map(WebApplication app, CollectionStore store, CollectionCovers covers, WishlistPicker picker)
    {
        app.MapPost("/api/collection/manual", async (ManualCollectionInput input, CancellationToken cancellation) =>
        {
            if (input.Error() is { } error) return Results.BadRequest(new { message = error });
            WishlistPicker.Hit? pick = null;
            if (input.AlbumPick is { } token)
            {
                pick = picker.Find(token);
                if (pick is null)
                    return Results.BadRequest(new { message = "Die Albumauswahl ist abgelaufen. Bitte suche neu oder speichere manuell." });
                if (pick.Album.Title != input.Title!.Trim() || pick.Album.Artist != input.Artist!.Trim())
                    return Results.BadRequest(new { message = "Titel oder Artist wurden geändert. Wähle das Album erneut oder speichere manuell." });
            }
            var row = input.Create(pick?.Album.Year);
            if (store.List().Any(input.Matches))
                return Results.Conflict(new { message = "Die Platte ist bereits in deiner Sammlung. Für eine andere Pressung gib die Ausgabe oder Katalognummer an." });
            var image = pick is not null ? await picker.Preview(pick, cancellation) : null;
            if (!store.TryAdd(input, row))
                return Results.Conflict(new { message = "Die Platte ist bereits in deiner Sammlung." });

            var hasCover = false;
            if (image is not null)
            {
                try { hasCover = covers.Save(row.Key, image, overwrite: false); }
                catch (IOException) { /* The locally saved record remains; artwork can be added later. */ }
                catch (UnauthorizedAccessException) { }
            }
            return Results.Json(row with { HasCover = hasCover }, statusCode: 201);
        });
    }
}
