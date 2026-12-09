# Incident Replay

**See related events together instead of jumping between log files.** Incident Replay parses local logs in C#, normalizes timestamps to UTC and merges events into one searchable timeline. It is an offline, single-user portfolio demo, not a monitoring agent or a production log processor.

![Incident Replay showing the fictional checkout outage and the selected event](docs/dashboard.png)

## Run in VS Code on macOS

1. Install the [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) (Arm64 on Apple Silicon).
2. Open the **IncidentReplay** directory in VS Code and run `dotnet run` in the terminal. The VS Code task **Incident Replay starten** does the same.
3. Go to [http://127.0.0.1:5195](http://127.0.0.1:5195) and click **Demo laden**. No packages, credentials or Docker required.

### Work the demo

The fictional checkout sometimes returns HTTP 504. Open **Trace ansehen** to isolate `req-81a`. Checkout reports a connection wait expiry at 10:42:16.108 UTC; the gateway logs the 504 200 ms later. The Database source separately reports queued connections. The inventory import overlaps, but lacks the request's trace ID: its role remains a hypothesis, not a conclusion. Clear the trace filter before using the general search again.

### Import your own logs

Choose a source name and paste or select a UTF-8 text file. Supported formats:

- **JSON Lines**, one object per line. Time: `timestamp`, `time`, `@timestamp`. Message: `message`, `msg`. Optional level: `level`, `severity`. Optional trace: `traceId`, `trace_id`, `correlationId`, `correlation_id`.
- **ISO text**: `2026-03-15T10:42:13.104Z WARN Checkout waiting trace=req-81a`. The time needs a date, seconds, and either `Z` or an explicit offset. Levels and optional trace markers are normalized; unrecognized levels display as UNKNOWN.
- **Auto** detects each line as a JSON object or plain text. Bad lines are skipped, with up to 20 line-numbered explanations. The detail pane preserves the original line.

The browser keeps events in memory until a reload or **Sitzung leeren**. The C# server parses in memory and does not write uploaded content to disk. A request is limited to 500,000 characters, 8,000 characters per line, and 3,000 accepted events. The browser caps a session at 10,000 events. The UI shows milliseconds; the inspector keeps the available finer timestamp precision. It does not read multiline stack traces, read live log streams, fix clock drift, or infer root causes. Correlate logs only if the source clocks are reasonably aligned.

## Verify

With `dotnet run` running in one terminal:

```sh
python3 tests/smoke.py
```

The HTTP smoke test uses Python's standard library. It checks demo data, mixed imports, UTC normalization, offset-less and malformed lines, trace IDs, validation, and no server-side persistence of imported content.

Stack: .NET 10 / ASP.NET Core minimal API, C# generated regex and System.Text.Json, vanilla browser UI. Fictional data only. AI-assisted portfolio project.
