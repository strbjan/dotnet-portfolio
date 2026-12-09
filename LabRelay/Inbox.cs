using System.Security.Cryptography;
using System.Text.Json;

namespace LabRelay;

public record Receipt(long Sequence, DateTimeOffset Received, string Source, string Outcome, string? Key,
    int? Revision, string? Fingerprint, Report? Report, Issue[] Issues, long? RelatedSequence);
public record InboxView(Receipt[] Active, Receipt[] Events, int Accepted, int Rejected, int Duplicates, int Corrections);
public sealed class Inbox(string journal)
{
    private readonly object gate = new();
    private readonly List<Receipt> events = Load(journal);
    private readonly JsonSerializerOptions json = new(JsonSerializerDefaults.Web);
    private static List<Receipt> Load(string path) => File.Exists(path)
        ? JsonSerializer.Deserialize<List<Receipt>>(File.ReadAllText(path),new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? []
        : [];

    private Dictionary<string,Receipt> Latest() => events
        .Where(e => e.Outcome is "accepted" or "corrected")
        .GroupBy(e => e.Key!,StringComparer.Ordinal)
        .ToDictionary(g => g.Key,g => g.Last(),StringComparer.Ordinal);

    public InboxView View()
    {
        lock(gate)
        {
            return new(Latest().Values.OrderByDescending(x=>x.Sequence).ToArray(),events.AsEnumerable().Reverse().ToArray(),
                events.Count(e=>e.Outcome=="accepted"),events.Count(e=>e.Outcome=="rejected"),
                events.Count(e=>e.Outcome=="duplicate"),events.Count(e=>e.Outcome=="corrected"));
        }
    }

    public Receipt Ingest(ParseResult attempt,string source)
    {
        lock(gate)
        {
            var seq = events.Count == 0 ? 1 : events[^1].Sequence+1;
            var now = DateTimeOffset.UtcNow;
            var r = attempt.Report;
            Receipt Reject(string code,string path,string detail,Receipt? related=null) =>
                new(seq,now,source,"rejected",r?.Key,null,null,null,[new(code,path,detail)],related?.Sequence);
            Receipt outcome;
            if (r is null)
                outcome = new(seq,now,source,"rejected",null,null,null,null,attempt.Issues,null);
            else
            {
                var hash = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(r,json)));
                var latest = Latest().GetValueOrDefault(r.Key);
                var duplicate = events.LastOrDefault(e=>e.Key==r.Key && e.Fingerprint==hash && e.Outcome is "accepted" or "corrected");
                if (duplicate is not null)
                    outcome = new(seq,now,source,"duplicate",r.Key,duplicate.Revision,hash,null,[],duplicate.Sequence);
                else if (latest is null && r.Status=="corrected")
                    outcome = Reject("missing-original","DiagnosticReport.identifier","No accepted report exists for this correction.");
                else if (latest is not null && r.Subject!=latest.Report!.Subject)
                    outcome = Reject("subject-changed","DiagnosticReport.subject","A revision cannot change the subject of an existing report.",latest);
                else if (latest is not null && r.Code!=latest.Report!.Code)
                    outcome = Reject("report-code-changed","DiagnosticReport.code","A revision cannot change the report code.",latest);
                else if (latest is not null && r.Status!="corrected")
                    outcome = Reject("identifier-conflict","DiagnosticReport.identifier","This identifier already exists with different content. Send a correction instead.",latest);
                else if (latest is not null && r.Issued<=latest.Report!.Issued)
                    outcome = Reject("stale-correction","DiagnosticReport.issued","The correction must be newer than the active version.",latest);
                else
                    outcome = new(seq,now,source,latest is null?"accepted":"corrected",r.Key,(latest?.Revision??0)+1,hash,r,[],latest?.Sequence);
            }

            // Write the replacement snapshot first. On an I/O failure, the in-memory state is unchanged.
            Save([.. events,outcome]);
            events.Add(outcome);
            return outcome;
        }
    }

    public void Reset()
    {
        lock(gate) { Save([]); events.Clear(); }
    }

    private void Save(List<Receipt> snapshot)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(journal)!);
        var temp = journal+".tmp";
        File.WriteAllBytes(temp,JsonSerializer.SerializeToUtf8Bytes(snapshot,json));
        File.Move(temp,journal,true);
    }
}
