using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

sealed record RatingRequest(string RequestId, Guid JobId, string Company, string Title, string? Location,
    string Url, DateTimeOffset RequestedAt);
sealed record RatingRequests(int Version, RatingRequest[] Requests);
sealed record RatingResponse(Guid? JobId, string? RequestId, string? SourceEventId, string? Url, int FitStars,
    string? FitReason, string? Summary, string[]? Requirements, string[]? Strengths, string[]? Gaps);
sealed record RatingResponses(int Version, RatingResponse[] Responses);
sealed record RatingState(int Requestable, int Pending, DateTimeOffset? LatestApplied, string? Problem, int NewlyQueued = 0);

/// <summary>Private request and response files. Never contacts a service or submits applications.</summary>
sealed class RatingSync(string directory, BoardStore store, ILogger<RatingSync> logger) : BackgroundService
{
    private const int MaxRows = 200;
    private const int MaxBytes = 256 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 8
    };
    private readonly object gate = new();
    private readonly string requestPath = Path.Combine(directory, "rating-requests.json");
    private readonly string responsePath = Path.Combine(directory, "rating-responses.json");
    private DateTimeOffset? latestApplied;
    private string? lastResponseHash;
    private string? responseProblem;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        do { lock (gate) CheckResponses(); }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public RatingState State() { lock (gate) return GetState(queue: false); }
    public RatingState QueueUnassessed() { lock (gate) return GetState(queue: true); }

    private RatingState GetState(bool queue)
    {
        var eligible = store.Read().Where(IsEligible).ToArray();
        var rowsById = eligible.ToDictionary(row => row.Id);
        try
        {
            var pending = LoadRequests().Where(r => rowsById.TryGetValue(r.JobId, out var job) && Matches(r, job)).ToList();
            var alreadyRequested = pending.Select(row => row.JobId).ToHashSet();
            var fresh = eligible.Where(row => !alreadyRequested.Contains(row.Id))
                .OrderByDescending(row => row.DiscoveredAt ?? row.UpdatedAt).ToArray();
            var queuedBatch = 0;
            if (queue && fresh.Length > 0)
            {
                var now = DateTimeOffset.UtcNow;
                foreach (var job in fresh.Take(Math.Max(0, MaxRows - pending.Count)))
                {
                    pending.Add(new(RequestId(job.Id, job.Url), job.Id, job.Company, job.Title,
                        string.IsNullOrWhiteSpace(job.Location) ? null : job.Location, job.Url, now));
                    if (JsonSerializer.SerializeToUtf8Bytes(new RatingRequests(1, pending.ToArray()), Json).Length > MaxBytes)
                    {
                        pending.RemoveAt(pending.Count - 1);
                        break;
                    }
                    queuedBatch++;
                }
                if (queuedBatch > 0)
                    BoardStore.WriteAtomically(requestPath, JsonSerializer.Serialize(new RatingRequests(1, pending.ToArray()), Json));
            }
            var atCapacity = pending.Count == MaxRows && fresh.Length > queuedBatch;
            return new(atCapacity ? 0 : fresh.Length - queuedBatch, pending.Count, latestApplied,
                responseProblem ?? (atCapacity ? "Maximal 200 Anfragen gleichzeitig. Bitte auf Rückmeldungen warten." : null), queuedBatch);
        }
        catch (Exception ex) when (FileError(ex))
        {
            logger.LogWarning("ApplyDesk rating requests could not be opened ({Kind}).", ex.GetType().Name);
            return new(0, 0, latestApplied, "Lokale Bewertungsanfragen konnten nicht gelesen oder gespeichert werden.");
        }
    }

    private void CheckResponses()
    {
        try
        {
            if (!File.Exists(responsePath)) { responseProblem = null; return; }
            var raw = InboxSync.ReadBounded(responsePath, MaxBytes);
            var hash = Convert.ToHexStringLower(SHA256.HashData(raw));
            if (hash == lastResponseHash) { responseProblem = null; return; }
            var data = JsonSerializer.Deserialize<RatingResponses>(raw, Json);
            if (data is null || data.Version != 1 || data.Responses is null || data.Responses.Length > MaxRows ||
                data.Responses.Any(row => !ValidResponse(row)))
                throw new InvalidDataException("Invalid rating response file.");
            if(data.Responses.Select(x=>x.JobId ?? InboxSync.IdFor(x.SourceEventId!)).Distinct().Count()!=data.Responses.Length)
                throw new InvalidDataException("Ambiguous rating responses for the same listing.");
            var requests = data.Responses.Any(r=>r.JobId is not null)
                ? LoadRequests().ToDictionary(row => row.RequestId, StringComparer.Ordinal) : new();
            var changed = store.Change(rows =>
            {
                var responseByJob = data.Responses.ToDictionary(x=>x.JobId ?? InboxSync.IdFor(x.SourceEventId!));
                var updated = false;
                for (var i = 0; i < rows.Count; i++)
                {
                    var job = rows[i];
                    if ((job.Assessment?.FitStars is not null && job.Assessment.Source != "instant") || !responseByJob.TryGetValue(job.Id, out var rating) ||
                        InboxSync.UrlKey(job.Url) is not { } currentUrl || currentUrl != InboxSync.UrlKey(rating.Url))
                        continue;
                    if (rating.RequestId is not null && (job.Status != "saved" || !requests.TryGetValue(rating.RequestId, out var pending) ||
                        !Matches(pending,job))) continue;
                    if (rating.SourceEventId is not null && job.ImportSource != "suggestion") continue;
                    // Update source-owned assessment only. Never change status, dates, title, URL or the user's notes.
                    var old = job.Assessment;
                    rows[i] = job with { Assessment = new(
                        InboxSync.Clean(rating.Summary) ?? old?.Summary,
                        InboxSync.TrimList(rating.Requirements) ?? old?.Requirements,
                        rating.FitStars,
                        InboxSync.Clean(rating.FitReason) ?? old?.FitReason,
                        InboxSync.TrimList(rating.Strengths) ?? old?.Strengths,
                        InboxSync.TrimList(rating.Gaps) ?? old?.Gaps) };
                    updated = true;
                }
                return updated;
            });
            if (changed) latestApplied = DateTimeOffset.UtcNow;
            // Do not change the private input files. Old releases ignore them; replay cannot overwrite ratings.
            // If matching jobs are not in the board yet, allow rechecking the same payload periodically.
            var materialized = store.Read().Where(j=>j.Assessment?.FitStars is not null && j.Assessment.Source != "instant").ToDictionary(j=>j.Id);
            if (data.Responses.All(r => materialized.TryGetValue(r.JobId ?? InboxSync.IdFor(r.SourceEventId!),out var job) &&
                InboxSync.UrlKey(job.Url) == InboxSync.UrlKey(r.Url)))
                lastResponseHash = hash;
            responseProblem = null;
        }
        catch (Exception ex) when (FileError(ex))
        {
            logger.LogWarning("ApplyDesk ratings could not be read ({Kind}).", ex.GetType().Name);
            responseProblem = "Lokale Bewertungsantworten konnten nicht übernommen werden.";
        }
    }

    private RatingRequest[] LoadRequests()
    {
        if (!File.Exists(requestPath)) return [];
        var result=JsonSerializer.Deserialize<RatingRequests>(InboxSync.ReadBounded(requestPath, MaxBytes), Json);
        if (result is null || result.Version != 1 || result.Requests is null || result.Requests.Length > MaxRows ||
            result.Requests.Any(row => row is null || !InboxSync.SafeId(row.RequestId) || row.JobId == Guid.Empty ||
                !InboxSync.ValidAdUrl(row.Url) || row.RequestId != RequestId(row.JobId, row.Url) ||
                string.IsNullOrWhiteSpace(row.Company) || string.IsNullOrWhiteSpace(row.Title)) ||
            result.Requests.Select(row=>row.RequestId).Distinct(StringComparer.Ordinal).Count()!=result.Requests.Length)
            throw new InvalidDataException("Invalid rating request file.");
        return result.Requests;
    }

    private static bool IsEligible(Job job) => job.Status == "saved" && (job.Assessment?.FitStars is null || job.Assessment.Source == "instant") && InboxSync.ValidAdUrl(job.Url);
    private static string RequestId(Guid id, string url) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"ApplyDesk/rating/v1/{id:D}/{InboxSync.UrlKey(url)}")));
    private static bool Matches(RatingRequest pending, Job job) => pending.JobId == job.Id &&
        pending.RequestId == RequestId(job.Id,job.Url) && InboxSync.UrlKey(pending.Url) == InboxSync.UrlKey(job.Url);

    private static bool ValidResponse(RatingResponse? row)
    {
        if (row is null || !InboxSync.ValidAdUrl(row.Url) || row.FitStars is < 1 or > 5 ||
            row.FitReason?.Length > 260 || row.Summary?.Length > 600 ||
            row.FitReason?.Any(char.IsControl) == true || row.Summary?.Any(char.IsControl) == true ||
            !InboxSync.CleanList(row.Requirements, 8, 180) ||
            !InboxSync.CleanList(row.Strengths, 5, 160) || !InboxSync.CleanList(row.Gaps, 5, 160))
            return false;
        return row.SourceEventId is not null
            ? InboxSync.SafeId(row.SourceEventId) && row.JobId is null && row.RequestId is null
            : row.JobId is { } id && id != Guid.Empty && InboxSync.SafeId(row.RequestId) &&
                row.RequestId == RequestId(id,row.Url!);
    }

    private static bool FileError(Exception ex) =>
        ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException;
}
