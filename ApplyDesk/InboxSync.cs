using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

sealed record InboxSnapshot(int Version, InboxEvent?[]? Events);
sealed record InboxEvent(string? EventId, string? Kind, string? Company, string? Title, string? Location,
    DateTimeOffset? AppliedAt, string? Url, DateTimeOffset? DiscoveredAt, string? Summary);
sealed record InboxStatus(string State, DateTimeOffset? CheckedAt, DateTimeOffset? LastImport, int Added,
    int DuplicateCount, string Message, int Updated = 0);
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
        if (snapshot is null || snapshot.Version is not (1 or 2) || snapshot.Events is null || snapshot.Events.Length > MaxEvents)
            throw new InvalidDataException("Invalid inbox snapshot.");
        var now = DateTimeOffset.UtcNow;
        var batch = snapshot.Events.Select(item => Validate(item, snapshot.Version, now)).ToArray();
        if (batch.Select(x => x.Item.EventId).Distinct(StringComparer.OrdinalIgnoreCase).Count() != batch.Length)
            throw new InvalidDataException("Duplicate event ID in snapshot.");

        var knownIds = ledger.EventIds.ToHashSet(StringComparer.Ordinal);
        var work = batch.Where(x => !knownIds.Contains(x.Item.EventId!.ToLowerInvariant())).ToArray();
        if (knownIds.Count + work.Length > MaxReceipts) throw new InvalidDataException("Receipt capacity reached.");

        int added = 0, duplicates = 0, promoted = 0, suggestions = 0, confirmations = 0;
        store.Change(rows =>
        {
            // Complete the same job once even when the producer's batch order is reversed.
            foreach (var (item, input, eventAt) in work.OrderBy(x => x.Item.Kind == "job-suggestion" ? 0 : 1)
                         .ThenBy(x => x.EventAt))
            {
                var jobId = IdFor(item.EventId!);
                var key = Key(input.Company!, input.Title!);
                var url = UrlKey(input.Url);
                var matches = rows.Select((job,index) => (Job:job, Index:index))
                    .Where(x => x.Job.Id == jobId || Key(x.Job.Company,x.Job.Title) == key ||
                        (url is not null && UrlKey(x.Job.Url) == url)).Take(2).ToArray();
                var isSuggestion = item.Kind == "job-suggestion";
                if (matches.Length != 0)
                {
                    if (!isSuggestion && matches is [{Job: var candidate, Index: var index}] &&
                        candidate.ImportSource == "suggestion" && Rules.CanMarkApplied(candidate))
                    {
                        rows[index] = Rules.AsApplied(candidate, eventAt, now);
                        promoted++;
                    }
                    else duplicates++;
                    continue;
                }
                var source = isSuggestion ? "suggestion" : "confirmation";
                rows.Add(Rules.Make(input, jobId, [new(null, input.Status!, eventAt)], now) with { ImportSource = source });
                added++;
                if (isSuggestion) suggestions++;
                else confirmations++;
            }
            return added + promoted > 0;
        });
        foreach (var (item, _, _) in work) knownIds.Add(item.EventId!.ToLowerInvariant());
        var message = new[] {
            suggestions > 0 ? $"{suggestions} Stellenvorschläge übernommen." : null,
            confirmations > 0 ? $"{confirmations} bestätigte Bewerbungen übernommen." : null,
            promoted > 0 ? $"{promoted} Vorschläge als beworben bestätigt." : null
        }.Where(m => m is not null).ToArray();
        var result = new InboxStatus("ready", now, added + promoted > 0 ? now : ledger.Status?.LastImport,
            added, duplicates, message.Length > 0 ? string.Join(" ",message)
                : work.Length > 0 ? "Keine neuen Stellen. Vorhandene Einträge bleiben unverändert."
                : "Keine neuen Bestätigungen oder Vorschläge.", promoted);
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

    private static (InboxEvent Item, JobInput Input, DateTimeOffset EventAt) Validate(InboxEvent? item, int version, DateTimeOffset now)
    {
        if (item is null || !SafeId(item.EventId)) throw new InvalidDataException("Invalid local event.");
        var isSuggestion = item.Kind == "job-suggestion";
        var eventAt = isSuggestion ? item.DiscoveredAt : item.AppliedAt;
        if (eventAt is not { } at || at.Year < 2000 || at > now.AddHours(24) ||
            (isSuggestion ? version != 2 || item.AppliedAt is not null || !ValidAdUrl(item.Url)
                : item.Kind != "application-confirmed" || item.DiscoveredAt is not null || item.Summary is not null ||
                  (item.Url is not null && (version != 2 || !ValidAdUrl(item.Url)))))
            throw new InvalidDataException("Invalid local event.");
        var input = new JobInput(item.Company, item.Title, item.Location, isSuggestion ? "saved" : "applied",
            item.Url, null, null, item.Summary);
        if (Rules.Validate(input) is not null || item.Summary?.Length > 600 ||
            new[] { item.Company, item.Title, item.Location, item.Url, item.Summary }
                .Any(value => value?.Any(char.IsControl) == true))
            throw new InvalidDataException("Invalid local event metadata.");
        return (item, input, at);
    }

    private static bool ValidAdUrl(string? value) =>
        Uri.TryCreate(value?.Trim(), UriKind.Absolute, out var url) && url.Scheme == "https" &&
        url.HostNameType == UriHostNameType.Dns && url.Host.Contains('.') &&
        !url.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) && !url.IsLoopback &&
        string.IsNullOrEmpty(url.UserInfo);

    private static string? UrlKey(string? value)
    {
        if (!Uri.TryCreate(value?.Trim(), UriKind.Absolute, out var url) ||
            url.Scheme is not ("https" or "http") || string.IsNullOrEmpty(url.Host))
            return null;
        static bool Tracking(string term)
        {
            var key = term.Split('=', 2)[0];
            return key.StartsWith("utm_", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("fbclid", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("gclid", StringComparison.OrdinalIgnoreCase);
        }
        var query = string.Join("&", url.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Where(x => !Tracking(x)));
        // Job IDs in paths and query strings are case-sensitive; fragments sometimes identify an SPA advert.
        return url.IdnHost.ToLowerInvariant() + (url.IsDefaultPort ? "" : ":" + url.Port) + "/" +
            url.AbsolutePath.Trim('/') + (query.Length == 0 ? "" : "?" + query) + url.Fragment;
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
