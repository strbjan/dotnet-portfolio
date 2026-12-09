# LabRelay

**A .NET 10 integration workbench for synthetic HL7 FHIR R4 lab-result bundles.** It demonstrates how a receiving system can accept a report, detect a repeated message, explain a rejection, and preserve the original when a correction arrives.

This is an independent portfolio project. It is not a CGM product, ELGA integration, clinical decision tool, or full FHIR validator. **Use fictional data only.**

## Review without installing anything

[Download the recording](https://raw.githubusercontent.com/strbjan/dotnet-portfolio/main/LabRelay/docs/demo.html) (save as `demo.html` if it opens as text). Open the downloaded file in your browser and choose **Replay full demo**. This standalone page replays four recorded responses from the .NET API; it needs no server, accounts or network access.

1. **EVT-001 · Accepted**: two observations are linked to `demo-lab-042`; revision 1 is active.
2. **EVT-002 · Duplicate**: the same bundle arrives with resource entries reordered. Its normalized fingerprint matches EVT-001 and does not create another revision.
3. **EVT-003 · Rejected**: the second result points to an observation missing from the bundle. The event shows `DiagnosticReport.result[1]`; the accepted report remains active.
4. **EVT-004 · Corrected**: the same report identifier and subject arrive with a newer issue time. Revision 2 becomes active and the inspection panel shows the previous and current synthetic values.

## Run locally

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). No packages outside the .NET shared framework, database server or secrets are required.

```bash
git clone https://github.com/strbjan/dotnet-portfolio.git
cd dotnet-portfolio/LabRelay
dotnet run
```

Open [http://127.0.0.1:5196](http://127.0.0.1:5196). On the live workbench, use **Run full demo** or submit individual fixtures. The live version also includes subject mismatch, stale correction and malformed JSON fixtures. **Clear inbox** resets the local journal after confirmation.

To exercise the real JSON API (from the same computer):

```bash
curl -fsS http://127.0.0.1:5196/api/fixtures/final -o /tmp/labrelay-final.json
curl -sS -H 'Content-Type: application/fhir+json' \
  --data-binary @/tmp/labrelay-final.json http://127.0.0.1:5196/api/reports
```

The API returns `201` for newly accepted reports, `200` for duplicate or corrected events, `422` with field-level issues for rejects, and `413` for an oversized submission. `GET /api/inbox` returns the active reports, audit receipts and outcome counts.

## What to inspect in the code

| File | Responsibility |
| --- | --- |
| [FhirInput.cs](FhirInput.cs) | Parse bounded JSON, enforce the narrow demo profile and resolve relative `Observation/{id}` result references. |
| [Inbox.cs](Inbox.cs) | Normalize report identity, fingerprint the validated projection, deduplicate replays and apply version rules. Persist receipt snapshots before exposing changes. |
| [Program.cs](Program.cs) | ASP.NET Core endpoints and local static interface. |
| [scripts/smoke.py](scripts/smoke.py) | Integration checks against the actual API, including persistence after restart and concurrent retries. |
| [scripts/make_demo.py](scripts/make_demo.py) | Record an isolated run and generate the no-install HTML replay. |

```bash
python3 scripts/smoke.py
python3 scripts/make_demo.py
```

The single-process demo persists a local JSON journal in `data/journal.json` (override via `LABRELAY_JOURNAL`). Quarantined bundles retain reason codes and paths, not their raw submitted bodies. A correction must preserve the stable identifier, subject and report code, and be newer than the active version. A failed correction leaves the active version unchanged.

The code demonstrates selected fields from [FHIR R4 DiagnosticReport](https://hl7.org/fhir/R4/diagnosticreport.html) and [Observation](https://hl7.org/fhir/R4/observation.html); it does not implement a production FHIR server, terminology validation, authentication, retention policy, or HL7 conformance testing. The stricter local profile deliberately uses reserved example domains, fake references and invented units. Do not expose the live demo to the public internet or use it for real health records.
