# LabRelay

[![LabRelay checks](https://github.com/strbjan/dotnet-portfolio/actions/workflows/labrelay.yml/badge.svg)](https://github.com/strbjan/dotnet-portfolio/actions/workflows/labrelay.yml)

**Can a lab report survive a receiver outage and a lost acknowledgement?** LabRelay is a two-service .NET 10 workbench for that question. A simulated laboratory processes FHIR R4 bundles, a separately running practice receives them over HTTP, and each service records its own evidence in SQLite.

Independent portfolio project. **Synthetic data only.** No CGM, ELGA, production FHIR server, or clinical interpretation.

## Review in under a minute

**[Download the desktop app for macOS or Windows](../LabRelayDesktop/).** Run the live failure scenario without installing .NET or a database.

**[Open the portfolio comparison](https://jnstbr.com/labrelay-en.html).** It compares the durable receiver with a test-only append-on-every-delivery receiver using the same lost-ACK scenario. For a live local run instead, open the desktop app.

**Look for “Correction committed; acknowledgement never arrived”.** The receiver has already saved revision 2. The lab has no acknowledgement. Advance one step and check the same message ID: the retry closes the outbox entry without applying revision 2 a second time.

- **[Download the interactive failure replay](https://raw.githubusercontent.com/strbjan/dotnet-portfolio/main/LabRelay/docs/resilience.html)**, save it as `resilience.html` if needed, and open it in a browser. Five recorded states from an integration run: offline, recovered, ACK lost after commit, duplicate ACK, operator replay.
- **[Watch the 22-second overview](https://github.com/strbjan/dotnet-portfolio/raw/refs/heads/main/LabRelay/docs/walkthrough.mp4)**. Silent visual summary rendered from the recorded test trace.
- **[Download the intake replay](https://raw.githubusercontent.com/strbjan/dotnet-portfolio/main/LabRelay/docs/demo.html)** to inspect an accepted bundle, duplicate, missing observation, and corrected value side by side. Both HTML files run without installing .NET; they replay captured results rather than launching a server.

## Run both services on your Mac

Install [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), then:

```bash
git clone https://github.com/strbjan/dotnet-portfolio.git
cd dotnet-portfolio/LabRelay
bash scripts/run-demo.sh
```

Open [Delivery control](http://127.0.0.1:5196/transport.html) and click **Run resilience demo**. Keep the terminal open; **Ctrl+C** shuts down both child processes. If you already have this repo locally, pull the latest version instead of cloning again.

The practice is a separate process on port `5197`. The app uses localhost by default; the first build restores Microsoft.Data.Sqlite from NuGet. Running `dotnet run` alone starts the lab and its intake tools, but not the practice. To inspect just the FHIR-specific side, open the [laboratory inbox](http://127.0.0.1:5196/) and run its four-step demo.

An optional [Compose file](compose.yaml) configures the same two roles in separate containers with separate volumes; only the lab port is published to host loopback. Native two-process execution is the verified path. Docker was not available in the test environment.

## Walk through the important failure

1. **Practice offline:** the lab accepts the bundle and commits its audit receipt and outbox row together. Delivery gets a real HTTP 503; no application exists at the practice.
2. **Practice online:** retry uses the same durable message ID. The practice writes revision 1 and acknowledges it.
3. **Lost ACK:** revision 2 is applied and committed at the receiver first. The response is intentionally withheld, so the sender sees a timeout instead of knowing it worked.
4. **Safe retry:** the receiver recognizes the ID in its database, returns a duplicate ACK, and leaves exactly one application for revision 2. Compare the same message ID in the outbox, delivery attempts, and receiver evidence.
5. **Permanent rejection:** select **Reject · 422** and queue a sample. It moves to **Needs review** rather than retrying forever. After returning the practice online, choose **Retry now** to replay the same message.

## Architecture and guarantees

[Engineering notes](docs/architecture.md) map the failure sequence to C# source, tests and tradeoffs.

```mermaid
flowchart LR
  B["Synthetic FHIR bundle"] --> V["Lab validator"]
  V --> T["One SQLite transaction: receipt + outbox"]
  T --> W["Delivery worker: claim + lease + attempt log"]
  W -->|"HTTP + stable message ID"| P["Practice: SQLite unique message ID"]
  P -->|"Applied or already-applied ACK"| W
  P -. "Commit, then simulated lost ACK" .-> W
```

- **At-least-once delivery attempts, one receiver-side application per version.** This is not exactly-once network delivery. The receiver deduplicates durably, rather than relying on a successful response or a memory cache.
- **Retry with a limit.** Transient failures back off exponentially. Permanent rejection or retry exhaustion requires review. If the sender dies mid-attempt, its durable lease expires and the same message can be retried. One report’s older outstanding revision blocks its newer revisions, not unrelated reports.
- **Audit evidence.** The outbox records the stable message ID, per-attempt result, retry schedule and durable receiver acknowledgement. Rejected FHIR bundles retain field-level codes and paths, not the rejected raw JSON.
- **Bounded demo.** One lab process and one receiver process, separate SQLite files, no consumer authentication, no production monitoring or deployment. The FHIR input is a deliberately narrow `Bundle/collection` demo profile using selected [DiagnosticReport](https://hl7.org/fhir/R4/diagnosticreport.html) and [Observation](https://hl7.org/fhir/R4/observation.html) fields, not a standards conformance claim.

Data lives in `data/lab.db` and `data/practice.db`; override both via `LABRELAY_DATA_DIR` when using the launcher. They are separate from the previous demo's JSON file. The intake's **Clear inbox** only clears the lab side. The guided transport demo uses a new synthetic identifier each time and does not clear either database.

## Reproduce the checks

The C# suite exercises real SQLite files, including a forced write rollback, late lease completion and stable replay IDs. GitHub Actions is configured to run it and both real HTTP suites on Linux and macOS, with a test report and the checked trace attached to each run.

```bash
dotnet test tests/LabRelay.Tests.csproj -c Release
python3 scripts/smoke.py
python3 scripts/transport_test.py /tmp/labrelay-trace.json
python3 scripts/make_transport_demo.py
# Optional: requires Pillow, DejaVu fonts and FFmpeg.
python3 scripts/render_walkthrough.py /tmp/labrelay-trace.json docs/walkthrough.mp4
```

To regenerate the portfolio’s two-step comparison, run `python3 scripts/retry_comparison.py /tmp/labrelay-retry.json`. Both sides send the same report and lose the first acknowledgement after the database commit. A test-only append-on-every-delivery receiver leaves two SQLite rows after retry; the actual LabRelay receiver leaves one. The control builds in a temporary directory and is never part of the application or its release packages.

The tests launch fresh local processes on temporary ports with temporary databases. Coverage includes normalization/deduplication, bad references and subjects, newer corrections, concurrent retries, actual receiver process downtime, sender/receiver restart, lost ACK after commit, forced sender termination before ACK, lease recovery, retry exhaustion, operator replay and per-report revision ordering.

| Read | What it shows |
| --- | --- |
| [FhirInput.cs](FhirInput.cs) | Bounded JSON, synthetic profile, and result-reference validation |
| [Inbox.cs](Inbox.cs) | Report identity, normalized retries and explicit correction rules |
| [TransportStore.cs](TransportStore.cs) | Transactional outbox, lease recovery, and durable attempts |
| [DeliveryWorker.cs](DeliveryWorker.cs) | HTTP, acknowledgement validation, retry and dead-letter classification |
| [Practice.cs](Practice.cs) | Independent idempotent receiver and after-commit ACK fault |
| [tests/ReliabilityTests.cs](tests/ReliabilityTests.cs) | C# tests for transaction rollback, leases, ordering, backoff and receiver invariants |
| [scripts/transport_test.py](scripts/transport_test.py) | End-to-end evidence across both processes and both databases |

This is an AI-assisted project intended for portfolio discussion, not software to deploy with patient records.
