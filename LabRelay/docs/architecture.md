# LabRelay engineering notes

## The hard case: commit succeeded, response was lost

The problem is not just that a request can fail. The caller also cannot tell a
failed write apart from a successful write whose response never came back.

```mermaid
sequenceDiagram
    participant A as Lab intake
    participant O as SQLite outbox
    participant W as .NET delivery worker
    participant P as Practice API
    participant I as Practice SQLite
    A->>O: Commit receipt and dispatch intent in one transaction
    W->>O: Claim message; persist attempt and lease
    W->>P: POST report revision with stable message ID
    P->>I: Commit one application for this revision
    Note over W,P: ACK does not reach sender
    W->>O: Record timeout and schedule retry
    W->>P: POST same message ID
    P->>I: Read committed application; increment duplicate ACK count
    P-->>W: already-applied
    W->>O: Mark delivered, only if this attempt owns the lease
```

The report identity is stable across corrections; an individual dispatch ID
is derived from the report identity, revision and canonical report fingerprint.
Transport retries reuse that ID. A new accepted revision has a new dispatch ID.
Transport attempts are not exactly-once. The actual guarantee here is one
receiver database application per report revision, even if the request repeats.

## Invariants and their evidence

| Invariant | What enforces it | What exercises it |
| --- | --- | --- |
| No receipt without dispatch intent for an accepted revision | A single SQLite transaction inserts both rows | [C# tests](../tests/ReliabilityTests.cs) force the outbox INSERT to fail and check that the new receipt rolled back |
| Reformatting or reordering the same content does not enqueue a new revision | Normalized business data is hashed and checked against accepted versions | C# tests and [HTTP intake suite](../scripts/smoke.py) replay the reordered bundle |
| A late completion can't close a newer attempt | Updates require the currently active attempt ID | C# test expires a lease then delivers its old ACK; [process suite](../scripts/transport_test.py) kills the actual sender |
| No application twice after an ambiguous failure | Practice database uniqueness and a durable duplicate ACK | C# test reopens SQLite; process suite checks a real HTTP timeout after commit and restarts the practice |
| One blocked report does not stop unrelated reports | Selection blocks newer versions by report key, not by global queue position | C# test sends another report while a failed revision awaits review |
| No unbounded automatic retries | Persisted attempt budget, exponential backoff and manual replay with same ID | C# test advances the claim clock; process suite waits through real retry exhaustion |

## Choices and limits

- **SQLite instead of a separate broker.** A compact, reproducible demo with two independent databases. A broker alone would not make the intake write and notification atomic. A production design would need tenancy and operational planning, plus a shared store or broker strategy before scaling across nodes.
- **One active worker per lab instance is the demo configuration.** Inbox sequencing also uses a process-local lock and in-memory event list. The lease protects against a stale completion; that does not make the entire application horizontally scalable. Production code would page audit history and assign sequence/uniqueness in the database.
- **Conservative error policy.** A transient failure gets a bounded retry; a permanent rejection goes to review. A failed older correction can block newer ones for that report. A production runbook would require a decision and audit trail for dropping or superseding a revision, not an automatic bypass.
- **No clinical or security claims.** Public artifacts contain only synthetic report data. The demo exposes reset and fault controls and is meant for loopback. Before real use: authenticate both services, separate operator permissions and demo controls, enforce validated profiles, redaction/retention, encrypted transport, and collect operational metrics such as oldest queued message age and dead-letter count.

## Short interview walkthrough

1. Open the recorded replay, advance to **Correction committed; acknowledgement never arrived**, and show the receiver already has revision 2 while the sender is still uncertain.
2. Advance to step 4 and compare the same message ID on both sides. The application count for revision 2 stays at one.
3. Open `TransportStore.Append` and `Practice.Receive` to show precisely where each SQLite transaction commits.
4. Open `OutboxWriteFailureAlsoRollsBackReceipt` and `LateCompletionCannotOverwriteTheCurrentLease`. These tests check failures, not just successful HTTP responses.
