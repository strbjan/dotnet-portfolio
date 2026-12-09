using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.VisualBasic.FileIO;

static class CollectionApi
{
    internal static void MapCollection(this WebApplication app, string directory, WishlistPicker picker)
    {
        var store = new CollectionStore(directory);
        var covers = new CollectionCovers(directory, store);
        covers.Map(app);
        AutoCovers.Map(app, store, covers, directory);
        ManualCollection.Map(app, store, covers, picker);
        app.MapGet("/api/collection", () => store.List().Select(row => row with { HasCover = covers.Exists(row.Key) }));
        app.MapPost("/api/collection/import", (ImportInput input) =>
        {
            if (string.IsNullOrWhiteSpace(input.Csv))
                return Results.BadRequest(new { message = "Wähle zuerst eine CSV-Datei aus." });
            if (input.Csv.Length > 1_048_576)
                return Results.BadRequest(new { message = "Die CSV-Datei darf maximal 1 MiB groß sein." });
            try { return Results.Ok(store.Import(DiscogsCsv.Parse(input.Csv))); }
            catch (FormatException error) { return Results.BadRequest(new { message = error.Message }); }
        });
        app.MapDelete("/api/collection", () =>
        {
            store.Clear();
            covers.Clear();
            return Results.NoContent();
        });
    }
}

record ImportInput(string? Csv);
record CollectionEntry(string Key, string ReleaseId, string Artist, string Title, string Label,
    string Format, string Catalog, string Released, string Folder, string PurchaseMonth)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool HasCover { get; init; }
}
record ImportResult(int Added, int Updated, int Unchanged, int Duplicates, int Total);

static class DiscogsCsv
{
    public static IEnumerable<CollectionEntry> Parse(string csv)
    {
        using var parser = new TextFieldParser(new StringReader(csv.TrimStart('\uFEFF')))
        {
            TextFieldType = FieldType.Delimited,
            HasFieldsEnclosedInQuotes = true,
            TrimWhiteSpace = true
        };
        // Stock Discogs export is comma-separated; accept common spreadsheet semicolon re-saves too.
        using var separator = new TextFieldParser(new StringReader(csv.TrimStart('\uFEFF')))
        {
            TextFieldType = FieldType.Delimited,
            HasFieldsEnclosedInQuotes = true
        };
        separator.SetDelimiters(",");
        parser.SetDelimiters(",");
        if ((Read(separator)?.Length ?? 0) <= 1) parser.SetDelimiters(";");
        var headers = Read(parser) ?? [];
        var indices = headers.Select((value, i) => (Key: Normalize(value), Index: i))
            .GroupBy(pair => pair.Key).ToDictionary(group => group.Key, group => group.First().Index);
        int Column(params string[] names)
        {
            foreach (var name in names) if (indices.TryGetValue(Normalize(name), out var index)) return index;
            return -1;
        }
        var artistCol = Column("Artist", "Künstler");
        var titleCol = Column("Title", "Titel");
        var idCol = Column("release_id", "Release ID", "Discogs Release ID");
        var labelCol = Column("Label");
        var formatCol = Column("Format");
        var catalogCol = Column("Catalog#", "Catalog Number", "Katalognummer");
        var releasedCol = Column("Released", "Year", "Jahr");
        var folderCol = Column("CollectionFolder", "Collection Folder", "Ordner");
        var monthCol = Column("Purchase Month", "Purchase Month (YYYY-MM)", "Kaufmonat", "Kaufmonat (YYYY-MM)");
        if (artistCol < 0 || titleCol < 0) throw new FormatException("Die CSV braucht die Spalten Artist und Title.");
        for (var index = 2; !parser.EndOfData; index++)
        {
            if (index > 10001) throw new FormatException("Maximal 10.000 Einträge pro Import.");
            var fields = Read(parser) ?? [];
            if (fields.All(string.IsNullOrWhiteSpace)) continue;
            if (fields.Length != headers.Length) throw new FormatException($"CSV-Eintrag {index}: Spaltenanzahl stimmt nicht.");
            string Get(int column, int limit = 500)
            {
                if (column < 0) return "";
                var value = fields[column].Trim();
                if (value.Length > limit) throw new FormatException($"CSV-Eintrag {index}: Ein Feld ist zu lang.");
                return value;
            }
            var artist = Get(artistCol);
            var title = Get(titleCol);
            if (artist.Length == 0 || title.Length == 0)
                throw new FormatException($"CSV-Eintrag {index}: Artist und Title dürfen nicht leer sein.");
            var release = Get(idCol, 40);
            if (release.Length != 0 && (!long.TryParse(release, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0))
                throw new FormatException($"CSV-Eintrag {index}: Ungültige Discogs-Release-ID.");
            if (release.Length != 0) release = release.TrimStart('0');
            var label = Get(labelCol);
            var format = Get(formatCol);
            var catalog = Get(catalogCol);
            var released = Get(releasedCol);
            var folder = Get(folderCol);
            var month = Get(monthCol, 7);
            if (month.Length != 0 && !DateOnly.TryParseExact(month + "-01", "yyyy-MM-dd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                throw new FormatException($"CSV-Eintrag {index}: Kaufmonat bitte als JJJJ-MM angeben.");
            var key = release.Length > 0 ? "discogs:" + release : Fingerprint(artist, title, label, format, catalog, released);
            yield return new(key, release, artist, title, label, format, catalog, released, folder, month);
        }
    }

    private static string[]? Read(TextFieldParser parser)
    {
        try { return parser.ReadFields(); }
        catch (MalformedLineException) { throw new FormatException($"CSV-Eintrag um Zeile {parser.ErrorLineNumber} ist nicht korrekt formatiert."); }
    }

    private static string Normalize(string value) =>
        new(value.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    private static string Fingerprint(params string[] values)
    {
        var canonical = JsonSerializer.Serialize(values.Select(s => s.Normalize().Trim().ToUpperInvariant()));
        return "fallback:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }
}

sealed class CollectionStore
{
    private readonly string path;
    private readonly object gate = new();
    private Dictionary<string, CollectionEntry> rows;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public CollectionStore(string directory)
    {
        Directory.CreateDirectory(directory);
        path = Path.Combine(directory, "collection.json");
        rows = File.Exists(path) ? JsonSerializer.Deserialize<Dictionary<string, CollectionEntry>>(File.ReadAllText(path), Json)
            ?? throw new InvalidDataException("collection.json contains no collection.") : [];
    }

    public CollectionEntry[] List()
    {
        lock (gate) return rows.Values.OrderBy(r => r.PurchaseMonth == "")
            .ThenByDescending(r => r.PurchaseMonth, StringComparer.Ordinal)
            .ThenBy(r => r.Artist, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.Title, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public ImportResult Import(IEnumerable<CollectionEntry> data)
    {
        // Parse the whole file before taking the write lock; a malformed row never commits earlier rows.
        var incoming = new Dictionary<string, CollectionEntry>(StringComparer.Ordinal);
        var duplicates = 0;
        foreach (var row in data)
        {
            if (incoming.TryGetValue(row.Key, out var previous)) duplicates++;
            incoming[row.Key] = previous is not null && row.PurchaseMonth == ""
                ? row with { PurchaseMonth = previous.PurchaseMonth } : row;
        }
        lock (gate)
        {
            var next = new Dictionary<string, CollectionEntry>(rows);
            var added = 0; var updated = 0; var unchanged = 0;
            foreach (var (key, value) in incoming)
            {
                var row = value;
                if (!next.TryGetValue(key, out var previous)) added++;
                else
                {
                    if (row.PurchaseMonth == "") row = row with { PurchaseMonth = previous.PurchaseMonth };
                    if (row == previous) unchanged++;
                    else updated++;
                }
                next[key] = row;
            }
            if (added != 0 || updated != 0) Save(next);
            return new(added, updated, unchanged, duplicates, rows.Count);
        }
    }

    public bool TryAdd(ManualCollectionInput input, CollectionEntry entry)
    {
        lock (gate)
        {
            if (rows.ContainsKey(entry.Key) || rows.Values.Any(row => input.Matches(row))) return false;
            var next = new Dictionary<string, CollectionEntry>(rows) { [entry.Key] = entry };
            Save(next);
            return true;
        }
    }

    public bool Contains(string key) { lock (gate) return rows.ContainsKey(key); }

    public CollectionEntry? Get(string key) { lock (gate) return rows.GetValueOrDefault(key); }

    public void Clear() { lock (gate) Save([]); }

    private void Save(Dictionary<string, CollectionEntry> next)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(next, Json));
            File.Move(temporary, path, overwrite: true);
            rows = next;
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
