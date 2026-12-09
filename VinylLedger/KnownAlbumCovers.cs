using System.Globalization;
using System.Text;

// Canonical album identities verified in MusicBrainz. This is deliberately not a
// title-only fallback: every identity requires the corresponding artist alias.
internal static class KnownAlbumCovers
{
    internal sealed record Identity(string Title, string[] Artists, Guid Group, Guid Release)
    {
        internal Uri Alternate => new($"https://coverartarchive.org/release/{Release:D}/front-250");
    }

    private static readonly Identity[] Catalog =
    [
        new("Ye", ["Kanye West", "Ye"],
            Guid.Parse("6448381d-9d98-4f84-b99d-733b6acde906"),
            Guid.Parse("09aa7622-b935-48bc-834b-495040a74ff3")),
        new("Nevermind", ["Nirvana"],
            Guid.Parse("1b022e01-4da6-387b-8658-8678046e4cef"),
            Guid.Parse("c31c0754-3f52-427f-8708-5a84c485ec32")),
        new("Mos Def & Talib Kweli Are Black Star", ["Black Star", "Mos Def & Talib Kweli Are Black Star", "Mos Def & Talib Kweli"],
            Guid.Parse("aaa445c1-5f73-37c0-b53a-2444b279c538"),
            Guid.Parse("1283af64-03f2-43fc-8c64-0a439d1bb43b")),
        new("All Eyez on Me", ["2Pac", "Tupac", "Tupac Shakur"],
            Guid.Parse("e2621417-9236-36b4-9f9e-376c416dc4b0"),
            Guid.Parse("824fdbf5-1f6d-42b9-9cb2-d68d56eab348"))
    ];

    internal static Identity? Match(string title, string artist)
    {
        var titleKey = Key(title);
        var artistKey = Key(artist);
        return Catalog.FirstOrDefault(x => Key(x.Title) == titleKey && x.Artists.Any(a => Key(a) == artistKey));
    }

    internal static Uri? Alternate(Guid group) => Catalog.FirstOrDefault(x => x.Group == group)?.Alternate;

    private static string Key(string value) =>
        new(value.Normalize(NormalizationForm.FormD).Where(c => char.IsLetterOrDigit(c) &&
            CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).Select(char.ToLowerInvariant).ToArray());
}
