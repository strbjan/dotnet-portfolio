using System.Text.Json.Serialization;

record RecordRow(Guid Id, string Title, string Artist, string Format, string Art, int Budget, OfferRow[] Offers)
{
    public int? AlbumYear { get; init; }
    public string? AlbumEntity { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool HasAlbumCover { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsDemo { get; init; }
}
record OfferRow(Guid Id, string Seller, string Grade, int Price, int Shipping, string Url)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public int Total => Price + Shipping;
}

record RecordInput(string? Title, string? Artist, string? Format, string? Art, int Budget, Guid? AlbumPick = null)
{
    internal static readonly string[] Covers = ["sun", "wave", "grid", "groove"];
    public string? Error() =>
        string.IsNullOrWhiteSpace(Title) || Title.Length > 90 ? "Titel: 1–90 Zeichen." :
        string.IsNullOrWhiteSpace(Artist) || Artist.Length > 90 ? "Artist: 1–90 Zeichen." :
        Format?.Length > 120 ? "Ausgabe: maximal 120 Zeichen." :
        !Covers.Contains(Art) ? "Unbekanntes Cover." :
        Budget is < 1 or > 100_000_000 ? "Budget: 0,01 € bis 1.000.000 €." : null;

    public RecordRow Materialize(Guid id, OfferRow[] offers) =>
        new(id, Title!.Trim(), Artist!.Trim(), Format?.Trim() ?? "", Art!, Budget, offers);
}

record OfferInput(string? Seller, string? Grade, int Price, int Shipping, string? Url)
{
    internal static readonly string[] Grades = ["M", "NM", "VG+", "VG", "G+", "G", "F", "P", "?"];
    public string? Error() =>
        string.IsNullOrWhiteSpace(Seller) || Seller.Length > 80 ? "Shop: 1–80 Zeichen." :
        !Grades.Contains(Grade) ? "Unbekannter Plattenzustand." :
        Price is < 0 or > 100_000_000 || Shipping is < 0 or > 100_000_000 ? "Preis und Versand: 0 € bis 1.000.000 €." :
        !string.IsNullOrWhiteSpace(Url) && (Url.Length > 2048 || !Uri.TryCreate(Url.Trim(), UriKind.Absolute, out var uri)
            || (uri.Scheme != "https" && uri.Scheme != "http") || string.IsNullOrEmpty(uri.Host)) ? "Bitte einen HTTP(S)-Link eingeben." :
        null;

    public OfferRow Materialize(Guid id) =>
        new(id, Seller!.Trim(), Grade!, Price, Shipping, Url?.Trim() ?? "");
}

static class Demo
{
    public static RecordRow[] Sample() =>
    [
        Album("After Hours Transit", "Bronze Circuit", "2×LP · 1996 Pressung", "sun", 6800,
            ("Needle Exchange", "VG+", 4400, 690), ("Stereo Corner", "NM", 5600, 480), ("Wax Archive", "VG+", 6300, 750)),
        Album("Low End Frequency", "Signal Method", "LP · Reissue", "wave", 4000,
            ("Vinyl Bureau", "NM", 3590, 550), ("Stereo Corner", "VG+", 3100, 490)),
        Album("Midnight on Mercer", "Night Register", "LP · Gatefold", "grid", 4800,
            ("Wax Archive", "VG", 4700, 620)),
        Album("Dust & Tape", "Kite Division", "2×LP · Black Vinyl", "groove", 5200)
    ];

    internal static bool IsExample(RecordRow row) => row.IsDemo ||
        (row.Title, row.Artist) is ("After Hours Transit", "Bronze Circuit") or
            ("Low End Frequency", "Signal Method") or ("Midnight on Mercer", "Night Register") or
            ("Dust & Tape", "Kite Division");

    private static RecordRow Album(string title, string artist, string format, string art, int budget,
        params (string Seller, string Grade, int Price, int Shipping)[] offers) =>
        new(Guid.NewGuid(), title, artist, format, art, budget,
            offers.Select(o => new OfferRow(Guid.NewGuid(), o.Seller, o.Grade, o.Price, o.Shipping, "")).ToArray()) { IsDemo = true };
}
