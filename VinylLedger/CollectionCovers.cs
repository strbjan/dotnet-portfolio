using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

sealed class CollectionCovers(string dataDirectory, CollectionStore collection)
{
    internal const int MaximumBytes = 5 * 1024 * 1024;
    private readonly string directory = Path.Combine(dataDirectory, "covers");
    private readonly object gate = new();

    internal void Map(WebApplication app)
    {
        app.MapGet("/api/collection/{key}/cover", (string key) =>
        {
            if (!collection.Contains(key)) return Results.NotFound();
            lock (gate)
            {
                var path = PathFor(key);
                if (!File.Exists(path) || new FileInfo(path).Length > MaximumBytes)
                    return Results.NotFound();
                var bytes = File.ReadAllBytes(path);
                return TypeOf(bytes) is { } type ? Results.File(bytes, type) : Results.NotFound();
            }
        });
        app.MapPost("/api/collection/{key}/cover", async (string key, HttpRequest request, CancellationToken cancellation) =>
        {
            if (!collection.Contains(key)) return Results.NotFound();
            if (request.ContentLength > MaximumBytes) return TooLarge();
            // The request is binary, not a path or a caller-supplied MIME type.
            using var image = new MemoryStream();
            var chunk = new byte[16384];
            int read;
            while ((read = await request.Body.ReadAsync(chunk, cancellation)) != 0)
            {
                if (image.Length + read > MaximumBytes) return TooLarge();
                image.Write(chunk, 0, read);
            }
            var bytes = image.ToArray();
            if (TypeOf(bytes) is null)
                return Results.BadRequest(new { message = "Nur PNG, JPEG oder WebP mit gültigen Bildabmessungen sind erlaubt (max. 6.000 Pixel pro Seite, 24 MP)." });
            return Save(key, bytes, overwrite: true) ? Results.NoContent() : Results.NotFound();
        });
        app.MapDelete("/api/collection/{key}/cover", (string key) =>
        {
            if (!collection.Contains(key)) return Results.NotFound();
            lock (gate) File.Delete(PathFor(key));
            return Results.NoContent();
        });
    }

    private static IResult TooLarge() =>
        Results.BadRequest(new { message = "Das Cover darf höchstens 5 MiB groß sein." });

    internal bool Exists(string key) { lock (gate) return File.Exists(PathFor(key)); }

    internal void Clear()
    {
        lock (gate)
        {
            if (!Directory.Exists(directory)) return;
            foreach (var path in Directory.EnumerateFiles(directory, "*.cover"))
            {
                var hash = Path.GetFileNameWithoutExtension(path);
                if (hash.Length == 64 && hash.All(Uri.IsHexDigit)) File.Delete(path);
            }
        }
    }

    internal bool Save(string key, byte[] bytes, bool overwrite)
    {
        lock (gate)
        {
            if (!collection.Contains(key)) return false;
            Directory.CreateDirectory(directory);
            var path = PathFor(key);
            if (!overwrite && File.Exists(path)) return false;
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temporary, bytes);
                File.Move(temporary, path, overwrite: true);
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
            return true;
        }
    }

    private string PathFor(string key)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        return Path.Combine(directory, hash + ".cover");
    }

    internal static string? TypeOf(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 33 && bytes[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) &&
            BinaryPrimitives.ReadUInt32BigEndian(bytes[8..]) == 13 && bytes.Slice(12, 4).SequenceEqual("IHDR"u8))
            return Valid(BinaryPrimitives.ReadUInt32BigEndian(bytes[16..]), BinaryPrimitives.ReadUInt32BigEndian(bytes[20..])) ? "image/png" : null;

        if (bytes.Length >= 30 && bytes[..4].SequenceEqual("RIFF"u8) && bytes.Slice(8, 4).SequenceEqual("WEBP"u8) &&
            (long)BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]) + 8 == bytes.Length)
        {
            var chunk = bytes.Slice(12, 4);
            var length = BinaryPrimitives.ReadUInt32LittleEndian(bytes[16..]);
            if (length > bytes.Length - 20) return null;
            if (chunk.SequenceEqual("VP8X"u8) && length == 10)
                return Valid(1 + UInt24(bytes[24..]), 1 + UInt24(bytes[27..])) ? "image/webp" : null;
            if (chunk.SequenceEqual("VP8L"u8) && length >= 5 && bytes[20] == 0x2F)
            {
                var dimensions = BinaryPrimitives.ReadUInt32LittleEndian(bytes[21..]);
                return Valid(1 + (dimensions & 0x3FFF), 1 + ((dimensions >> 14) & 0x3FFF)) ? "image/webp" : null;
            }
            if (chunk.SequenceEqual("VP8 "u8) && length >= 10 && bytes.Slice(23, 3).SequenceEqual(new byte[] { 0x9D, 0x01, 0x2A }))
                return Valid((uint)(BinaryPrimitives.ReadUInt16LittleEndian(bytes[26..]) & 0x3FFF),
                    (uint)(BinaryPrimitives.ReadUInt16LittleEndian(bytes[28..]) & 0x3FFF)) ? "image/webp" : null;
            return null;
        }

        if (bytes.Length < 12 || bytes[0] != 0xFF || bytes[1] != 0xD8) return null;
        // Locate a JPEG Start of Frame segment before compressed scan data.
        for (var index = 2; index + 3 < bytes.Length;)
        {
            if (bytes[index++] != 0xFF) return null;
            while (index < bytes.Length && bytes[index] == 0xFF) index++;
            if (index + 2 >= bytes.Length) return null;
            var marker = bytes[index++];
            if (marker is 0xD9 or 0xDA or 0x00) break;
            if (marker == 0x01 || marker is >= 0xD0 and <= 0xD7) continue;
            var length = BinaryPrimitives.ReadUInt16BigEndian(bytes[index..]);
            if (length < 2 || index + length > bytes.Length) return null;
            if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
                return length >= 8 && Valid(BinaryPrimitives.ReadUInt16BigEndian(bytes[(index + 5)..]),
                    BinaryPrimitives.ReadUInt16BigEndian(bytes[(index + 3)..])) ? "image/jpeg" : null;
            index += length;
        }
        return null;
    }

    private static uint UInt24(ReadOnlySpan<byte> value) =>
        (uint)(value[0] | value[1] << 8 | value[2] << 16);

    private static bool Valid(uint width, uint height) =>
        width is >= 1 and <= 6000 && height is >= 1 and <= 6000 && (long)width * height <= 24_000_000;
}
