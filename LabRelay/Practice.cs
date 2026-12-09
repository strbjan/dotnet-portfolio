using Microsoft.Data.Sqlite;

namespace LabRelay;

public record PracticeDecision(string Outcome,bool DropAck=false);

public sealed class Practice(string path)
{
    private readonly string path=Initialize(path);

    private static string Initialize(string file)
    {
        using var db=Db.Open(file);
        Db.Exec(db,null,"""
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS practice_inbox(
              message_id TEXT PRIMARY KEY, correlation_id TEXT NOT NULL, report_key TEXT NOT NULL,
              revision INTEGER NOT NULL, hash TEXT NOT NULL, applied INTEGER NOT NULL,
              duplicate_acks INTEGER NOT NULL DEFAULT 0, report TEXT NOT NULL,
              UNIQUE(report_key,revision));
            CREATE TABLE IF NOT EXISTS simulation(id INTEGER PRIMARY KEY CHECK(id=1),fault TEXT NOT NULL);
            INSERT OR IGNORE INTO simulation VALUES(1,'online');
            """);
        return file;
    }

    private static string Fault(SqliteConnection db,SqliteTransaction? tx)
    {
        using var cmd=Db.Cmd(db,tx,"SELECT fault FROM simulation WHERE id=1");
        return (string)cmd.ExecuteScalar()!;
    }

    public PracticeView View()
    {
        using var db=Db.Open(path);using var tx=db.BeginTransaction(deferred:true);
        using var cmd=Db.Cmd(db,tx,"SELECT message_id,correlation_id,report_key,revision,hash,applied,duplicate_acks,report FROM practice_inbox ORDER BY applied DESC,rowid DESC LIMIT 100");
        var receipts=new List<PracticeReceipt>();
        using(var rd=cmd.ExecuteReader())
        while(rd.Read())receipts.Add(new(rd.GetString(0),rd.GetString(1),rd.GetString(2),rd.GetInt32(3),
            rd.GetString(4),Db.Date(rd.GetInt64(5)),rd.GetInt32(6),Db.Decode<Report>(rd.GetString(7))));
        return new(Fault(db,tx),receipts.ToArray());
    }

    public bool Change(string mode)
    {
        if(mode is not ("online" or "offline" or "drop-next-ack" or "reject"))return false;
        using var db=Db.Open(path);Db.Exec(db,null,"UPDATE simulation SET fault=$mode WHERE id=1",("$mode",mode));return true;
    }

    public void Reset()
    {
        using var db=Db.Open(path);using var tx=db.BeginTransaction();
        Db.Exec(db,tx,"DELETE FROM practice_inbox; UPDATE simulation SET fault='online' WHERE id=1;");tx.Commit();
    }

    public PracticeDecision Receive(Delivery m)
    {
        if(!Valid(m))return new("invalid");
        using var db=Db.Open(path);using var tx=db.BeginTransaction();
        var fault=Fault(db,tx);
        if(fault=="offline")return new("offline");
        if(fault=="reject")return new("rejected");
        string? knownId=null,knownHash=null;
        using(var cmd=Db.Cmd(db,tx,"SELECT message_id,hash FROM practice_inbox WHERE message_id=$id OR (report_key=$key AND revision=$rev) LIMIT 1",
            ("$id",m.MessageId),("$key",m.Report.Key),("$rev",m.Revision)))
        using(var rd=cmd.ExecuteReader())
        if(rd.Read()){knownId=rd.GetString(0);knownHash=rd.GetString(1);}
        if(knownId is not null)
        {
            if(knownHash!=m.Fingerprint||knownId!=m.MessageId)return new("conflict");
            Db.Exec(db,tx,"UPDATE practice_inbox SET duplicate_acks=duplicate_acks+1 WHERE message_id=$id",("$id",knownId));
            tx.Commit();
            return new("already-applied");
        }
        Db.Exec(db,tx,"""
            INSERT INTO practice_inbox(message_id,correlation_id,report_key,revision,hash,applied,report)
            VALUES($id,$correlation,$key,$rev,$hash,$at,$body)
            """,("$id",m.MessageId),("$correlation",m.CorrelationId),("$key",m.Report.Key),("$rev",m.Revision),
            ("$hash",m.Fingerprint),("$at",Db.At(DateTimeOffset.UtcNow)),("$body",Db.Encode(m.Report)));
        if(fault=="drop-next-ack")Db.Exec(db,tx,"UPDATE simulation SET fault='online' WHERE id=1");
        tx.Commit(); // The simulated lost ACK happens *after* this durable write.
        return new("applied",fault=="drop-next-ack");
    }

    private static bool Valid(Delivery m)
    {
        var r=m.Report;
        if(r is null||m.Revision<1||m.Sequence<1||r.Results is null||r.Results.Length is <1 or >50||
           !Demo(r.Key)||!Demo(r.ReportId)||!Demo(r.Code)||r.Subject is null||!r.Subject.StartsWith("Patient/",StringComparison.Ordinal)||
           !Demo(r.Subject[8..])||r.Status is not ("final" or "corrected"))return false;
        if(r.Results.Any(v=>v is null||!Demo(v.Id)||!Demo(v.Code)||v.Unit!="demo units"||
            v.Label is not ("Demo analyte A" or "Demo analyte B" or "Synthetic measurement")))return false;
        return m.Fingerprint==Db.Hash(r)&&m.MessageId=="msg-"+Db.Hash($"{r.Key}:{m.Revision}:{m.Fingerprint}")[..24]
            &&m.CorrelationId=="trace-"+Db.Hash(r.Key)[..12];
    }
    private static bool Demo(string? value) => value is { Length: > 5 and <=41 } &&
        value.StartsWith("demo-",StringComparison.Ordinal) && value.All(c=>c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-');

    public static void Map(WebApplication app)
    {
        app.MapGet("/health",()=>Results.Ok(new{service="practice"}));
        app.MapGet("/practice/state",(Practice practice)=>practice.View());
        app.MapPost("/practice/fault/{mode}",(string mode,HttpRequest request,Practice p)=>
            !request.HasJsonContentType()?Results.StatusCode(415):p.Change(mode)?Results.NoContent():Results.BadRequest());
        app.MapPost("/practice/reset",(HttpRequest request,Practice p)=>{
            if(!request.HasJsonContentType())return Results.StatusCode(415);
            p.Reset();return Results.NoContent();
        });
        app.MapPost("/practice/inbox",async (Delivery message,Practice p,HttpContext ctx)=>{
            var decision=p.Receive(message);
            if(decision.DropAck)
            {
                // Outwait the sender timeout to model a lost response after a successful commit.
                try { await Task.Delay(TimeSpan.FromSeconds(8),ctx.RequestAborted); }
                catch(OperationCanceledException) when(ctx.RequestAborted.IsCancellationRequested) { }
                ctx.Abort();return Results.Empty;
            }
            return decision.Outcome switch
            {
                "offline"=>Results.StatusCode(503),
                "invalid"=>Results.BadRequest(),
                "rejected"=>Results.UnprocessableEntity(),
                "conflict"=>Results.Conflict(),
                _=>Results.Ok(new Ack(message.MessageId,decision.Outcome))
            };
        });
    }
}
