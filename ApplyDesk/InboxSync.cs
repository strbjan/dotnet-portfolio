using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

sealed record InboxSnapshot(int Version, InboxEvent?[]? Events);
sealed record InboxEvent(string? EventId, string? Kind, string? Company, string? Title, string? Location,
    DateTimeOffset? AppliedAt);
sealed record InboxStatus(string State, DateTimeOffset? CheckedAt, DateTimeOffset? LastImport, int Added,
    int DuplicateCount, string Message);
sealed record InboxLedger(string[] EventIds, string? LastBatch, InboxStatus? Status);

/// <summary>Consumes local metadata only; does not connect to a mailbox or accept uploads over HTTP.</summary>
sealed class InboxSync(string directory, BoardStore store, ILogger<InboxSync> logger) : BackgroundService
{
    private const int MaxBytes = 256 * 1024;
    private const int MaxEvents = 500;
    private const int MaxReceipts = 20_000;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 8
    };
    private readonly SemaphoreSlim gate = new(1, 1);
    private InboxStatus status = new("pending", null, null, 0, 0, "Lokaler Import wird geprüft.");
    private string? lastReadHash;
    private InboxLedger? ledger;
    public InboxStatus Read() => Volatile.Read(ref status);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        do { await CheckAsync(stoppingToken); }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public async Task<InboxStatus> CheckAsync(CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            return Process();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            // Do not log paths, record contents, or exception messages.
            logger.LogWarning("ApplyDesk inbox import was not completed ({Kind}).", ex.GetType().Name);
            return Set("error", "Lokaler Import nicht möglich. Datei oder Importprotokoll prüfen.");
        }
        finally { gate.Release(); }
    }

    private InboxStatus Process()
    {
        var path = Path.Combine(directory, "sync-inbox.json");
        var receipts = Path.Combine(directory, "sync-receipts.json");
        if (!File.Exists(path)) return Set("waiting", "Wartet auf eine lokale Importdatei.");
        var bytes = ReadBounded(path, MaxBytes);
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        if (hash == lastReadHash && Read().State == "ready")
            return Read();

        ledger ??= LoadLedger(receipts);
        if (ledger.LastBatch == hash && ledger.Status is { } known)
        {
            lastReadHash = hash;
            return Publish(known);
        }

        var snapshot = JsonSerializer.Deserialize<InboxSnapshot>(bytes, Json);
        if (snapshot is null || snapshot.Version != 1 || snapshot.Events is null || snapshot.Events.Length > MaxEvents)
            throw new InvalidDataException("Invalid inbox snapshot.");
        var now = DateTimeOffset.UtcNow;
        var batch = snapshot.Events.Select(item => Validate(item, now)).ToArray();
        if (batch.Select(x => x.Item.EventId).Distinct(StringComparer.OrdinalIgnoreCase).Count() != batch.Length)
            throw new InvalidDataException("Duplicate event ID in snapshot.");

        var knownIds = ledger.EventIds.ToHashSet(StringComparer.Ordinal);
        var work = batch.Where(x => !knownIds.Contains(x.Item.EventId!.ToLowerInvariant())).ToArray();
        if (knownIds.Count + work.Length > MaxReceipts) throw new InvalidDataException("Receipt capacity reached.");

        int added = 0, duplicates = 0;
        store.Change(rows =>
        {
            var jobKeys = rows.Select(j => Key(j.Company, j.Title)).ToHashSet();
            var jobIds = rows.Select(j => j.Id).ToHashSet();
            foreach (var (item, input) in work)
            {
                var jobId = IdFor(item.EventId!);
                var key = Key(input.Company!, input.Title!);
                if (jobIds.Contains(jobId) || !jobKeys.Add(key))
                {
                    duplicates++;
                    continue;
                }
                var submitted = item.AppliedAt!.Value;
                rows.Add(Rules.Make(input, jobId, [new(null, "applied", submitted)], now));
                added++;
            }
            return added > 0;
        });
        foreach (var (item, _) in work) knownIds.Add(item.EventId!.ToLowerInvariant());
        var result = new InboxStatus("ready", now, added > 0 ? now : ledger.Status?.LastImport,
            added, duplicates, added > 0 ? $"{added} bestätigte Bewerbungen übernommen."
                : work.Length > 0 ? "Keine neuen Stellen. Vorhandene Einträge bleiben unverändert."
                : "Keine neuen Bestätigungen.");
        var updated = new InboxLedger(knownIds.Order().ToArray(), hash, result);
        // Persist board first. If receipt write fails, a stable row GUID and company/title matching
        // detect the repeated batch on recovery. Use an atomic replace, as for the board itself.
        BoardStore.WriteAtomically(receipts, JsonSerializer.Serialize(updated, Json));
        ledger = updated;
        lastReadHash = hash;
        return Publish(result);
    }

    private static byte[] ReadBounded(string path, int maxBytes)
    {
        if (new FileInfo(path).LinkTarget is not null) throw new InvalidDataException("Invalid local file.");
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (file.Length > maxBytes) throw new InvalidDataException("Local file too large.");
        var data = new byte[maxBytes + 1];
        var bytes = file.ReadAtLeast(data, data.Length, false);
        if (bytes > maxBytes) throw new InvalidDataException("Local file too large.");
        return data[..bytes];
    }

    private static InboxLedger LoadLedger(string path)
    {
        if (!File.Exists(path)) return new([], null, null);
        var ledger = JsonSerializer.Deserialize<InboxLedger>(ReadBounded(path, 1_500_000), Json);
        if (ledger is null || ledger.EventIds is null || ledger.EventIds.Length > MaxReceipts ||
            ledger.EventIds.Any(id => !SafeId(id))) throw new InvalidDataException("Invalid receipts.");
        return ledger;
    }

    private static (InboxEvent Item, JobInput Input) Validate(InboxEvent? item, DateTimeOffset now)
    {
        if (item is null || !SafeId(item.EventId) || item.Kind != "application-confirmed" ||
            item.AppliedAt is not { } at || at.Year < 2000 || at > now.AddHours(24))
            throw new InvalidDataException("Invalid local event.");
        var input = new JobInput(item.Company, item.Title, item.Location, "applied", null, null, null, null);
        if (Rules.Validate(input) is not null ||
            new[] { item.Company, item.Title, item.Location }.Any(value => value?.Any(char.IsControl) == true))
            throw new InvalidDataException("Invalid local event metadata.");
        return (item, input);
    }

    private static bool SafeId(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigit);
    private static Guid IdFor(string sourceId) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes("ApplyDesk/v1/" + sourceId.ToLowerInvariant())).AsSpan(0, 16));
    private static (string Company, string Title) Key(string company, string title) => (Normalize(company), Normalize(title));
    private static string Normalize(string text) => string.Join(' ', text.Normalize(NormalizationForm.FormKC)
        .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();
    private InboxStatus Publish(InboxStatus value)
    {
        Volatile.Write(ref status, value);
        return value;
    }
    private InboxStatus Set(string state, string message) =>
        Publish(new(state, DateTimeOffset.UtcNow, Read().LastImport ?? ledger?.Status?.LastImport, 0, 0, message));
}
