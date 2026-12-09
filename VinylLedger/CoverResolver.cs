using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

sealed record CoverResolution(string Status)
{
    internal byte[]? Image { get; init; }
}

sealed partial class CoverResolver(HttpClient http)
{
    private static readonly Uri Wikidata = new("https://www.wikidata.org/w/api.php");
    // album, studio album, compilation album; intentionally excludes singles, EPs and ambiguous types.
    private static readonly HashSet<string> Albums = ["Q482994", "Q208569", "Q222910"];
    private const int JsonLimit = 2 * 1024 * 1024;

    internal async Task<CoverResolution> Resolve(string title, string artist, CancellationToken cancellation, bool useAlternateCover = false)
    {
        if (title.Length is 0 or > 180 || artist.Length is 0 or > 180)
            return new("unmatched");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(TimeSpan.FromSeconds(useAlternateCover ? 28 : 18));
        try
        {
            if (KnownAlbumCovers.Match(title, artist) is { } known)
            {
                var knownImage = await Preview(known.Group, limit.Token);
                return knownImage is null ? new("unavailable") : new("found") { Image = knownImage };
            }

            using var search = await Wiki("action=wbsearchentities&language=en&uselang=en&type=item&limit=20&search=" +
                Uri.EscapeDataString(SearchTitle(title, artist)), limit.Token);
            var results = Array(search.RootElement, "search");
            var itemIds = results.Select(x => String(x, "id")).Where(IsQid).Distinct().Take(20).ToArray();
            if (itemIds.Length == 0) return new("unmatched");

            using var entities = await Entities(itemIds, "labels|aliases|claims", limit.Token);
            var albums = ItemEntities(entities.RootElement).Where(entity =>
                SameAlbum(entity, title, artist) &&
                Claims(entity, "P31").Select(x => String(x, "id")).Any(Albums.Contains))
                .Select(entity => new
                {
                    Performers = Claims(entity, "P175").Select(x => String(x, "id")).Where(IsQid).Distinct().ToArray(),
                    Groups = Claims(entity, "P436").Where(x => x.ValueKind == JsonValueKind.String)
                        .Select(x => Guid.TryParseExact(x.GetString(), "D", out var id) && id != Guid.Empty ? id : Guid.Empty)
                        .Where(x => x != Guid.Empty).Distinct().ToArray()
                }).Where(x => x.Performers.Length > 0 && x.Groups.Length > 0).ToArray();
            var performerIds = albums.SelectMany(x => x.Performers).Distinct().ToArray();
            if (performerIds.Length == 0) return new("unmatched");
            if (performerIds.Length > 50) return new("ambiguous");

            using var artists = await Entities(performerIds, "labels|aliases", limit.Token);
            var exact = ItemEntities(artists.RootElement).Where(x => SameName(x, artist, isArtist: true))
                .Select(x => String(x, "id")).Where(IsQid).ToHashSet(StringComparer.Ordinal);
            var matching = albums.Where(x => x.Performers.Length == 1 && x.Performers.All(exact.Contains))
                .SelectMany(x => x.Groups).Distinct().ToArray();
            if (matching.Length == 0) return new("unmatched");
            if (matching.Length != 1) return new("ambiguous");

            var image = useAlternateCover ? await Preview(matching[0], limit.Token) : await Archive(matching[0], limit.Token);
            return image is null ? new("unavailable") : new("found") { Image = image };
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        { return new("provider-error"); }
        catch (HttpRequestException)
        { return new("provider-error"); }
        catch (IOException)
        { return new("provider-error"); }
        catch (JsonException)
        { return new("provider-error"); }
    }

    internal static HttpClient NewClient()
    {
        var client = new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli
        }) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("CrateIndex/1.1 (+https://github.com/strbjan/dotnet-portfolio)");
        return client;
    }

    internal async Task<AlbumCandidate[]> FindAlbums(string title, CancellationToken cancellation)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(TimeSpan.FromSeconds(18));
        using var search = await Wiki("action=wbsearchentities&language=en&uselang=en&type=item&limit=18&search=" +
            Uri.EscapeDataString(title), limit.Token);
        var ids = Array(search.RootElement, "search").Select(x => String(x, "id")).Where(IsQid).Distinct().Take(18).ToArray();
        if (ids.Length == 0) return [];

        using var items = await Entities(ids, "labels|aliases|claims", limit.Token);
        var found = ItemEntities(items.RootElement).Where(entity =>
            Claims(entity, "P31").Select(x => String(x, "id")).Any(Albums.Contains))
            .Select(entity => new
            {
                Id = String(entity, "id"),
                Title = AlbumSuffix().Replace(Names(entity).FirstOrDefault(n => n.Length != 0) ?? "", ""),
                Artists = Claims(entity, "P175").Select(x => String(x, "id")).Where(IsQid).Distinct().ToArray(),
                Groups = Claims(entity, "P436").Where(x => x.ValueKind == JsonValueKind.String)
                    .Select(x => Guid.TryParseExact(x.GetString(), "D", out var id) ? id : Guid.Empty)
                    .Where(x => x != Guid.Empty).Distinct().ToArray(),
                Years = Claims(entity, "P577").Select(ReadYear).OfType<int>().Distinct().Order().ToArray(),
                Exact = OrderName(entity, title)
            }).Where(x => IsQid(x.Id) && x.Title.Length is > 0 and <= 90 && x.Exact < 2 && x.Artists.Length is > 0 and <= 4)
            .OrderBy(x => x.Exact).Take(8).ToArray();
        var artists = found.SelectMany(x => x.Artists).Distinct().ToArray();
        if (artists.Length == 0) return [];
        using var people = await Entities(artists, "labels|aliases", limit.Token);
        var names = ItemEntities(people.RootElement).GroupBy(x => String(x, "id"))
            .ToDictionary(g => g.Key, g => Names(g.First()).FirstOrDefault(n => n.Length != 0) ?? "");
        return found.Where(x => x.Artists.All(id => names.TryGetValue(id, out var n) && n.Length > 0))
            .Select(x => new AlbumCandidate(x.Id, x.Title, string.Join(" / ", x.Artists.Select(id => names[id])),
                x.Years.Length > 0 ? x.Years[0] : null, x.Groups.Length == 1 ? x.Groups[0] : null))
            .Where(x => x.Artist.Length <= 90).ToArray();
    }

    private static int OrderName(JsonElement entity, string query)
    {
        var key = Name(query);
        if (key.Length == 0) return 2;
        var prefix = false;
        foreach (var value in Names(entity).Concat(Claims(entity, "P1476").Select(x => String(x, "text"))))
        {
            var name = Name(value);
            if (name == key) return 0;
            if (name.StartsWith(key + " ", StringComparison.Ordinal)) prefix = true;
        }
        return prefix ? 1 : 2;
    }

    private static int? ReadYear(JsonElement value)
    {
        var time = String(value, "time");
        var precision = Property(value, "precision");
        return time.Length >= 5 && time[0] == '+' && int.TryParse(time.AsSpan(1,4), out var year) &&
            year is >= 1850 and <= 2100 && precision.ValueKind == JsonValueKind.Number &&
            precision.TryGetInt32(out var level) && level >= 9 ? year : null;
    }

    internal async Task<byte[]?> Preview(Guid group, CancellationToken cancellation)
    {
        // This MusicBrainz-verified alternate release has the corresponding front cover on a separate IA CDN.
        // https://musicbrainz.org/release/7bbec021-3923-485c-b322-6fc5fcee452e/cover-art
        var alternate = group == Guid.Parse("bd62a5df-6643-3aef-b129-9d4e6e296022")
            ? new Uri("https://coverartarchive.org/release/7bbec021-3923-485c-b322-6fc5fcee452e/front-250") : KnownAlbumCovers.Alternate(group);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            var result = await Archive(group, limit.Token, 1_048_576);
            if (result is not null || alternate is null) return result;
        }
        catch (Exception error) when (alternate is not null && !cancellation.IsCancellationRequested &&
            error is OperationCanceledException or HttpRequestException or IOException)
        {
            // Keep the lookup bounded even when the primary CDN is temporarily unavailable.
        }
        using var fallbackLimit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        fallbackLimit.CancelAfter(TimeSpan.FromSeconds(10));
        return await ArchiveImage(alternate!, fallbackLimit.Token, 1_048_576);
    }

    private Task<JsonDocument> Entities(IEnumerable<string> ids, string props, CancellationToken cancellation) =>
        Wiki("action=wbgetentities&ids=" + Uri.EscapeDataString(string.Join("|", ids))
             + "&props=" + Uri.EscapeDataString(props) + "&languages=en%7Cde&languagefallback=1", cancellation);

    private async Task<JsonDocument> Wiki(string parameters, CancellationToken cancellation)
    {
        var url = new Uri(Wikidata + "?" + parameters + "&format=json&maxlag=5");
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellation);
        response.EnsureSuccessStatusCode();
        var bytes = await ReadLimited(response, JsonLimit, cancellation);
        var document = JsonDocument.Parse(bytes);
        if (Property(document.RootElement, "error").ValueKind != JsonValueKind.Undefined ||
            Property(document.RootElement, "success").ValueKind != JsonValueKind.Number)
        {
            document.Dispose();
            throw new JsonException("Invalid Wikidata response.");
        }
        return document;
    }

    private Task<byte[]?> Archive(Guid group, CancellationToken cancellation, int maximum = CollectionCovers.MaximumBytes) =>
        ArchiveImage(new Uri($"https://coverartarchive.org/release-group/{group:D}/front-250"), cancellation, maximum);

    private async Task<byte[]?> ArchiveImage(Uri current, CancellationToken cancellation, int maximum)
    {
        for (var hop = 0; hop < 5; hop++)
        {
            if (!TrustedArchive(current)) throw new HttpRequestException("Untrusted cover redirect.");
            using var response = await http.GetAsync(current, HttpCompletionOption.ResponseHeadersRead, cancellation);
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone) return null;
            if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
            {
                if (response.Headers.Location is not { } target ||
                    !Uri.TryCreate(current, target, out var redirected))
                    throw new HttpRequestException("Invalid cover redirect.");
                current = redirected;
                continue;
            }
            response.EnsureSuccessStatusCode();
            var mime = response.Content.Headers.ContentType?.MediaType;
            if (mime is not ("image/jpeg" or "image/png" or "image/webp")) return null;
            var bytes = await ReadLimited(response, maximum, cancellation);
            return CollectionCovers.TypeOf(bytes) == mime ? bytes : null;
        }
        throw new HttpRequestException("Too many cover redirects.");
    }

    private static bool TrustedArchive(Uri uri) =>
        uri.Scheme == "https" && uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
        (uri.IdnHost is "coverartarchive.org" or "archive.org" ||
         uri.IdnHost.EndsWith(".archive.org", StringComparison.Ordinal));

    private static async Task<byte[]> ReadLimited(HttpResponseMessage response, int maximum, CancellationToken cancellation)
    {
        if (response.Content.Headers.ContentLength > maximum) throw new IOException("Response exceeded size limit.");
        using var output = new MemoryStream();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellation);
        var chunk = new byte[16384];
        int length;
        while ((length = await stream.ReadAsync(chunk, cancellation)) != 0)
        {
            if (output.Length + length > maximum) throw new IOException("Response exceeded size limit.");
            output.Write(chunk, 0, length);
        }
        return output.ToArray();
    }

    private static IEnumerable<JsonElement> ItemEntities(JsonElement root)
    {
        var items = Property(root, "entities");
        return items.ValueKind == JsonValueKind.Object ? items.EnumerateObject().Select(x => x.Value) : [];
    }

    private static IEnumerable<JsonElement> Claims(JsonElement entity, string key) =>
        Array(Property(entity, "claims"), key).Where(x => String(x, "rank") != "deprecated")
            .Select(x => Property(Property(Property(x, "mainsnak"), "datavalue"), "value"));

    private static IEnumerable<string> Names(JsonElement entity)
    {
        foreach (var language in new[] { "en", "de" })
        {
            yield return String(Property(Property(entity, "labels"), language), "value");
            foreach (var alias in Array(Property(entity, "aliases"), language))
                yield return String(alias, "value");
        }
    }

    private static bool SameName(JsonElement entity, string name, bool isArtist = false)
    {
        var target = Name(name, isArtist);
        return target.Length != 0 && Names(entity).Any(item => target == Name(item, isArtist));
    }

    private static bool SameAlbum(JsonElement entity, string title, string artist)
    {
        var expected = new[] { Name(title), Name(SearchTitle(title, artist)) }.Where(x => x.Length != 0).ToHashSet();
        var titles = Names(entity).Concat(Claims(entity, "P1476").Select(x => String(x, "text")));
        return titles.Any(item => expected.Contains(Name(item)) || expected.Contains(Name(SearchTitle(item, artist))));
    }

    // Only the already-known exact artist prefix and Wikidata's "(album)" disambiguator may be removed.
    // No blanket stripping of edition/version suffixes and no fuzzy title match.
    private static string SearchTitle(string title, string artist)
    {
        var value = AlbumSuffix().Replace(title.Trim(), "");
        var credited = DiscogsArtistSuffix().Replace(artist.Trim(), "");
        if (credited.Length > 0 && value.StartsWith(credited, StringComparison.OrdinalIgnoreCase) &&
            value.Length > credited.Length && value[credited.Length] is ' ' or ':' or '-' or '–' or '—')
        {
            var rest = value[credited.Length..].TrimStart(' ', ':', '-', '–', '—');
            if (rest.Length > 1) return rest;
        }
        return value;
    }

    private static string Name(string name, bool isArtist = false)
    {
        var value = name.Normalize(NormalizationForm.FormKC).Trim();
        if (isArtist) value = DiscogsArtistSuffix().Replace(value, "");
        else value = AlbumSuffix().Replace(value, "");
        var normalized = new StringBuilder();
        foreach (var rune in value.Normalize(NormalizationForm.FormD).EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark) continue;
            if (Rune.IsLetterOrDigit(rune)) normalized.Append(Rune.ToUpperInvariant(rune));
            else if (rune.Value is not (39 or 0x2018 or 0x2019 or 0x2BC)) normalized.Append(' ');
        }
        return Whitespace().Replace(normalized.ToString().Trim(), " ");
    }

    private static JsonElement Property(JsonElement value, string key) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var found) ? found : default;
    private static IEnumerable<JsonElement> Array(JsonElement value, string key)
    {
        var items = Property(value, key);
        return items.ValueKind == JsonValueKind.Array ? items.EnumerateArray() : [];
    }
    private static string String(JsonElement value, string key)
    {
        var item = Property(value, key);
        return item.ValueKind == JsonValueKind.String ? item.GetString() ?? "" : "";
    }

    private static bool IsQid(string id) =>
        id.Length is >= 2 and <= 16 && id[0] == 'Q' && id.Skip(1).All(char.IsAsciiDigit);

    [GeneratedRegex(@"\s+")] private static partial Regex Whitespace();
    [GeneratedRegex(@"\s+\([1-9][0-9]*\)$")] private static partial Regex DiscogsArtistSuffix();
    [GeneratedRegex(@"\s+\(album\)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AlbumSuffix();
}

sealed record AlbumCandidate(string Entity, string Title, string Artist, int? Year, Guid? Group);
