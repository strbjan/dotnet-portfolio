using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace LabRelay;

public record Delivery(string MessageId, string CorrelationId, long Sequence, int Revision, string Fingerprint, Report Report);
public record Dispatch(long Sequence, string MessageId, string ReportKey, int Revision, string State,
    int Attempts, int CycleAttempts, DateTimeOffset Due, string? Result);
public record DispatchAttempt(long Id, string MessageId, int Number, DateTimeOffset At, string Outcome, string Detail);
public record OutboxView(Dispatch[] Messages, DispatchAttempt[] Attempts);
public record Claim(Delivery Message, long AttemptId, int CycleAttempts);
public record PracticeReceipt(string MessageId, string CorrelationId, string ReportKey, int Revision,
    string Fingerprint, DateTimeOffset Applied, int DuplicateAcks, Report Report);
public record PracticeView(string Fault, PracticeReceipt[] Applications);
public record Ack(string MessageId, string Outcome);

internal static class Db
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    internal static string Hash(Report r) => Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(r,Json)));
    internal static string Hash(string s) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
    internal static string Encode<T>(T value) => JsonSerializer.Serialize(value,Json);
    internal static T Decode<T>(string value) => JsonSerializer.Deserialize<T>(value,Json) ?? throw new InvalidDataException("Invalid stored record.");
    internal static long At(DateTimeOffset date) => date.ToUnixTimeMilliseconds();
    internal static DateTimeOffset Date(long value) => DateTimeOffset.FromUnixTimeMilliseconds(value);
    internal static SqliteConnection Open(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var db = new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,DefaultTimeout=5}.ToString());
        db.Open();
        using var command = Cmd(db,null,"PRAGMA foreign_keys=ON; PRAGMA synchronous=FULL;");
        command.ExecuteNonQuery();
        return db;
    }
    internal static SqliteCommand Cmd(SqliteConnection db,SqliteTransaction? tx,string sql,params (string Name,object? Value)[] values)
    {
        var cmd=db.CreateCommand();cmd.CommandText=sql;cmd.Transaction=tx;
        foreach(var (name,value) in values)cmd.Parameters.AddWithValue(name,value??DBNull.Value);
        return cmd;
    }
    internal static int Exec(SqliteConnection db,SqliteTransaction? tx,string sql,params (string Name,object? Value)[] values)
    {
        using var cmd=Cmd(db,tx,sql,values);return cmd.ExecuteNonQuery();
    }
}

public sealed class TransportStore
{
    private readonly string path;
    public const int Limit = 4;
    public TransportStore(string path)
    {
        this.path=path;
        using var db=Db.Open(path);
        Db.Exec(db,null,"""
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS receipts(sequence INTEGER PRIMARY KEY, payload TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS outbox(
               sequence INTEGER PRIMARY KEY REFERENCES receipts(sequence) ON DELETE CASCADE,
               message_id TEXT NOT NULL UNIQUE, report_key TEXT NOT NULL, revision INTEGER NOT NULL,
               body TEXT NOT NULL, state TEXT NOT NULL CHECK(state IN ('queued','sending','retry','delivered','dead')),
               attempts INTEGER NOT NULL DEFAULT 0, cycle INTEGER NOT NULL DEFAULT 0,
               due INTEGER NOT NULL, active_attempt INTEGER, result TEXT);
            CREATE INDEX IF NOT EXISTS ix_outbox_due ON outbox(state,due);
            CREATE INDEX IF NOT EXISTS ix_outbox_report ON outbox(report_key,revision);
            CREATE TABLE IF NOT EXISTS attempts(id INTEGER PRIMARY KEY AUTOINCREMENT,
               message_id TEXT NOT NULL REFERENCES outbox(message_id) ON DELETE CASCADE,
               number INTEGER NOT NULL, at INTEGER NOT NULL, outcome TEXT NOT NULL, detail TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS ix_attempts_message ON attempts(message_id,id);
            """);
    }

    public List<Receipt> Receipts() 
    {
        using var db=Db.Open(path);using var cmd=Db.Cmd(db,null,"SELECT payload FROM receipts ORDER BY sequence");
        using var reader=cmd.ExecuteReader();var list=new List<Receipt>();
        while(reader.Read())list.Add(Db.Decode<Receipt>(reader.GetString(0)));
        return list;
    }

    public void Append(Receipt receipt)
    {
        using var db=Db.Open(path);
        using var tx=db.BeginTransaction();
        Db.Exec(db,tx,"INSERT INTO receipts(sequence,payload) VALUES ($s,$p)",("$s",receipt.Sequence),("$p",Db.Encode(receipt)));
        if(receipt.Report is { } report && receipt.Revision is { } revision)
        {
            var fingerprint=receipt.Fingerprint!;
            var message=new Delivery("msg-"+Db.Hash($"{report.Key}:{revision}:{fingerprint}")[..24],
                "trace-"+Db.Hash(report.Key)[..12],receipt.Sequence,revision,fingerprint,report);
            Db.Exec(db,tx,"""
                INSERT INTO outbox(sequence,message_id,report_key,revision,body,state,due)
                VALUES($s,$id,$key,$rev,$body,'queued',$due)
                """,("$s",receipt.Sequence),("$id",message.MessageId),("$key",report.Key),("$rev",revision),
                ("$body",Db.Encode(message)),("$due",Db.At(receipt.Received)));
        }
        tx.Commit(); // Receipt and dispatch intent are never committed separately.
    }

    public void Reset()
    {
        using var db=Db.Open(path);Db.Exec(db,null,"DELETE FROM receipts");
    }

    public OutboxView View()
    {
        using var db=Db.Open(path);using var tx=db.BeginTransaction(deferred:true);
        var messages=new List<Dispatch>();var attempts=new List<DispatchAttempt>();
        using(var c=Db.Cmd(db,tx,"SELECT sequence,message_id,report_key,revision,state,attempts,cycle,due,result FROM outbox ORDER BY sequence DESC LIMIT 100"))
        using(var rd=c.ExecuteReader())
        while(rd.Read())messages.Add(new(rd.GetInt64(0),rd.GetString(1),rd.GetString(2),rd.GetInt32(3),rd.GetString(4),
            rd.GetInt32(5),rd.GetInt32(6),Db.Date(rd.GetInt64(7)),rd.IsDBNull(8)?null:rd.GetString(8)));
        using(var c=Db.Cmd(db,tx,"SELECT id,message_id,number,at,outcome,detail FROM attempts ORDER BY id DESC LIMIT 300"))
        using(var rd=c.ExecuteReader())
        while(rd.Read())attempts.Add(new(rd.GetInt64(0),rd.GetString(1),rd.GetInt32(2),Db.Date(rd.GetInt64(3)),rd.GetString(4),rd.GetString(5)));
        return new(messages.ToArray(),attempts.ToArray());
    }

    public Claim? Take(DateTimeOffset now)
    {
        using var db=Db.Open(path);using var tx=db.BeginTransaction();
        var ms=Db.At(now);
        Delivery message;int attempt,cycle;long? expired;
        using(var cmd=Db.Cmd(db,tx,"""
            SELECT a.body,a.attempts,a.cycle,a.active_attempt
            FROM outbox a
            WHERE a.state IN ('queued','retry','sending') AND a.due <= $now
              AND NOT EXISTS(SELECT 1 FROM outbox p WHERE p.report_key=a.report_key AND p.revision<a.revision AND p.state!='delivered')
            ORDER BY a.sequence LIMIT 1
            """,("$now",ms)))
        using(var rd=cmd.ExecuteReader())
        {
            if(!rd.Read())return null;
            message=Db.Decode<Delivery>(rd.GetString(0));attempt=rd.GetInt32(1)+1;cycle=rd.GetInt32(2)+1;
            expired=rd.IsDBNull(3)?null:rd.GetInt64(3);
        }
        if(expired is { } old)
            Db.Exec(db,tx,"UPDATE attempts SET outcome='lease-expired', detail='Sender did not record an outcome before its lease expired.' WHERE id=$id AND outcome='sending'",("$id",old));
        // A crash consumes an attempt too. Trash neither the message nor its history.
        if(cycle>Limit)
        {
            Db.Exec(db,tx,"UPDATE outbox SET state='dead',active_attempt=NULL,result='Retry budget exhausted after an interrupted attempt.' WHERE sequence=$seq",("$seq",message.Sequence));
            tx.Commit();
            return null;
        }
        Db.Exec(db,tx,"INSERT INTO attempts(message_id,number,at,outcome,detail) VALUES($id,$n,$at,'sending','Attempt started.')",
            ("$id",message.MessageId),("$n",attempt),("$at",ms));
        using var last=Db.Cmd(db,tx,"SELECT last_insert_rowid()");
        var attemptId=Convert.ToInt64(last.ExecuteScalar(),CultureInfo.InvariantCulture);
        Db.Exec(db,tx,"UPDATE outbox SET state='sending',attempts=$n,cycle=$c,due=$lease,active_attempt=$a WHERE sequence=$s",
            ("$n",attempt),("$c",cycle),("$lease",Db.At(now.AddSeconds(6))),("$a",attemptId),("$s",message.Sequence));
        tx.Commit();
        return new(message,attemptId,cycle);
    }

    public void Finish(Claim claim,string outcome,string detail,bool transient,DateTimeOffset now)
    {
        var success=outcome is "applied" or "already-applied";
        var state=success?"delivered":transient&&claim.CycleAttempts<Limit?"retry":"dead";
        var delay=Math.Pow(2,claim.CycleAttempts-1);
        using var db=Db.Open(path);using var tx=db.BeginTransaction();
        if(Db.Exec(db,tx,"""
            UPDATE outbox SET state=$state,result=$detail,due=$due,active_attempt=NULL
            WHERE message_id=$id AND active_attempt=$a
            """,("$state",state),("$detail",detail),("$due",Db.At(state=="retry"?now.AddSeconds(delay):now)),
            ("$id",claim.Message.MessageId),("$a",claim.AttemptId))==1)
            Db.Exec(db,tx,"UPDATE attempts SET outcome=$o,detail=$d WHERE id=$id",
                ("$o",outcome),("$d",detail),("$id",claim.AttemptId));
        tx.Commit();
    }

    public bool Expedite(string messageId)
    {
        using var db=Db.Open(path);
        return Db.Exec(db,null,"""
            UPDATE outbox SET due=$now,state='retry',cycle=CASE WHEN state='dead' THEN 0 ELSE cycle END
            WHERE message_id=$id AND state IN ('queued','retry','dead')
            """,("$now",Db.At(DateTimeOffset.UtcNow)),("$id",messageId))==1;
    }
}
