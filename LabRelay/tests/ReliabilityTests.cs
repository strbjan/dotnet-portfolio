using Microsoft.Data.Sqlite;
using Xunit;

namespace LabRelay.Tests;

public sealed class ReliabilityTests : IDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("labrelay-tests-");
    private readonly TransportStore store;
    private readonly Inbox inbox;
    private readonly string practicePath;

    public ReliabilityTests()
    {
        store = new TransportStore(Path.Combine(directory.FullName, "lab.db"));
        inbox = new Inbox(store);
        practicePath = Path.Combine(directory.FullName, "practice.db");
    }

    [Fact]
    public void NormalizedReplayPreservesRevisionAndQueuesOnlyOneMessage()
    {
        var original = Submit("final");
        var replay = Submit("duplicate");

        Assert.Equal("duplicate", replay.Outcome);
        Assert.Equal(original.Sequence, replay.RelatedSequence);
        Assert.Equal(original.Fingerprint, replay.Fingerprint);
        Assert.Equal(1, Assert.Single(store.View().Messages).Revision);
        Assert.Equal(2, store.Receipts().Count);
    }

    [Theory]
    [InlineData("broken", "missing-observation")]
    [InlineData("mismatch", "subject-mismatch")]
    [InlineData("invalid-json", "malformed-json")]
    [InlineData("corrected", "missing-original")]
    public void RejectionIsAuditedButNeverQueued(string scenario, string issue)
    {
        var rejected = Submit(scenario);

        Assert.Equal("rejected", rejected.Outcome);
        Assert.Equal(issue, Assert.Single(rejected.Issues).Code);
        Assert.Equal(rejected.Sequence, Assert.Single(store.Receipts()).Sequence);
        Assert.Empty(store.View().Messages);
    }

    [Fact]
    public void OutboxWriteFailureAlsoRollsBackReceipt()
    {
        var original = Submit("final");
        // Force a real UNIQUE constraint failure on message_id, after the new receipt INSERT.
        var error = Assert.Throws<SqliteException>(() => store.Append(original with { Sequence = 2L }));

        Assert.Equal(2067, error.SqliteExtendedErrorCode); // SQLITE_CONSTRAINT_UNIQUE
        Assert.Equal(original.Sequence, Assert.Single(store.Receipts()).Sequence);
        Assert.Equal(original.Sequence, Assert.Single(store.View().Messages).Sequence);
    }

    [Fact]
    public void LateCompletionCannotOverwriteTheCurrentLease()
    {
        var start = Submit("final").Received.AddMilliseconds(10);
        var first = ClaimAt(start);
        Assert.Null(store.Take(start.AddSeconds(5)));
        var next = ClaimAt(start.AddSeconds(7));

        Assert.NotEqual(first.AttemptId, next.AttemptId);
        Assert.Equal(first.Message.MessageId, next.Message.MessageId);
        store.Finish(first, "applied", "Stale success", false, start.AddSeconds(8));

        Assert.Equal("sending", Assert.Single(store.View().Messages).State);
        var expired = Assert.Single(store.View().Attempts, x => x.Id == first.AttemptId);
        Assert.Equal("lease-expired", expired.Outcome);
        store.Finish(next, "already-applied", "Current acknowledgement", false, start.AddSeconds(8));
        Assert.Equal("delivered", Assert.Single(store.View().Messages).State);
    }

    [Fact]
    public void BackoffGrowsAndManualReplayKeepsIdentityAndHistory()
    {
        var time = Submit("final").Received.AddMilliseconds(10);
        string? messageId = null;
        for (var i = 1; i <= TransportStore.Limit; i++)
        {
            var attempt = ClaimAt(time);
            messageId ??= attempt.Message.MessageId;
            Assert.Equal(messageId, attempt.Message.MessageId);
            Assert.Equal(i, attempt.CycleAttempts);
            store.Finish(attempt, "http-503", "Practice unavailable", true, time);
            var row = Assert.Single(store.View().Messages);
            if (i == TransportStore.Limit)
            {
                Assert.Equal("dead", row.State);
                Assert.Null(store.Take(time.AddHours(1)));
                break;
            }
            Assert.Equal("retry", row.State);
            var delay = TimeSpan.FromSeconds(1 << (i - 1));
            Assert.Null(store.Take(time + delay - TimeSpan.FromMilliseconds(10)));
            time += delay;
        }

        Assert.NotNull(messageId);
        Assert.True(store.Expedite(messageId));
        var replay = ClaimAt(time.AddHours(1));
        Assert.Equal(messageId, replay.Message.MessageId);
        Assert.Equal(1, replay.CycleAttempts);
        Assert.Equal(TransportStore.Limit + 1, store.View().Attempts.Length);
    }

    [Fact]
    public void BlockedReportDoesNotStopUnrelatedReportFromDispatching()
    {
        var first = Submit("final", "12345678");
        Submit("corrected", "12345678");
        var unrelated = Submit("final", "abcd1234");
        var now = unrelated.Received.AddMilliseconds(10);

        var failed = ClaimAt(now);
        Assert.Equal(first.Sequence, failed.Message.Sequence);
        store.Finish(failed, "http-422", "Rejected", false, now);
        var other = ClaimAt(now);
        Assert.Equal(unrelated.Sequence, other.Message.Sequence);
        store.Finish(other, "applied", "OK", false, now);

        Assert.Null(store.Take(now.AddHours(1)));
        Assert.True(store.Expedite(failed.Message.MessageId));
        var replay = ClaimAt(now.AddHours(1));
        store.Finish(replay, "applied", "OK", false, now.AddHours(1));
        Assert.Equal(2, ClaimAt(now.AddHours(1)).Message.Revision);
    }

    [Fact]
    public void LostAckStillPersistsApplicationAndDeduplicatesAfterReopen()
    {
        var time = Submit("final").Received.AddMilliseconds(10);
        var message = ClaimAt(time).Message;
        var practice = new Practice(practicePath);
        Assert.True(practice.Change("drop-next-ack"));
        var received = practice.Receive(message);
        Assert.True(received.DropAck);
        Assert.Equal("applied", received.Outcome);

        var reopened = new Practice(practicePath);
        var duplicate = reopened.Receive(message);
        Assert.Equal("already-applied", duplicate.Outcome);
        Assert.False(duplicate.DropAck);
        var receipt = Assert.Single(reopened.View().Applications);
        Assert.Equal(message.MessageId, receipt.MessageId);
        Assert.Equal(1, receipt.DuplicateAcks);
    }

    private Receipt Submit(string scenario, string? batch = null) =>
        inbox.Ingest(FhirInput.Parse(Fixtures.Payload(scenario, batch)), "test");

    private Claim ClaimAt(DateTimeOffset now) => Assert.IsType<Claim>(store.Take(now));

    public void Dispose()
    {
        // Wait for test connections to dispose normally; release idle handles on Windows too.
        SqliteConnection.ClearAllPools();
        directory.Delete(recursive: true);
    }
}
