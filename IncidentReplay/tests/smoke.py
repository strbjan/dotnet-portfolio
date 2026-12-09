"""Run against Incident Replay (start it first with dotnet run)."""
import json
from urllib.error import HTTPError
from urllib.parse import urljoin
from urllib.request import Request, urlopen

BASE = "http://127.0.0.1:5195/"


def request(path, data=None, expected=200, **extra):
    headers = {"Content-Type": "application/json", "X-Incident-Replay": "1", **extra}
    request = Request(urljoin(BASE, path), json.dumps(data).encode() if data else None, headers)
    try:
        result = urlopen(request, timeout=5)
    except HTTPError as response:
        result = response
    with result:
        body = result.read()
        assert result.status == expected, (path, result.status, body)
        return json.loads(body) if result.headers.get("Content-Type", "").startswith("application/json") else body


assert b"Incident Timeline" in request("/")
demo = request("api/demo")
assert len(demo) == 4 and sum(len(r["entries"]) for r in demo) == 22
assert all(not r["issues"] for r in demo)

payload = {
    "name": "Mixed logs", "format": "auto",
    "text": '\n'.join([
        '{"timestamp":"2026-03-15T11:42:00.001+01:00","level":"warn","message":"Delayed","traceId":"a-01"}',
        '2026-03-15T10:42:00.001Z ERROR Timeout trace=a-01',
        '2026-03-15T10:42:01 INFO Missing offset',
        '{bad json}',
        '2026-03-15T10:42:05.0012345Z DEBUG <example> & text',
    ])
}
result = request("api/parse", payload)
assert result["source"] == "Mixed logs"
assert result["rejected"] == 2 and [i["line"] for i in result["issues"]] == [3, 4]
first, second, third = result["entries"]
assert first["timestamp"] == second["timestamp"] == "2026-03-15T10:42:00.001+00:00"
assert first["traceId"] == second["traceId"] == "a-01"
assert [first["level"], second["level"], third["level"]] == ["WARN", "ERROR", "DEBUG"]
assert third["timestamp"] == "2026-03-15T10:42:05.0012345+00:00" and "<example>" in third["raw"]
assert request("api/parse", dict(payload, format="jsonl"))["rejected"] == 4
request("api/parse", dict(payload, name=""), expected=400)
request("api/parse", payload, expected=403, Origin="https://example.com")
assert request("api/demo") == demo  # imports are request-local, not written to server-side state
print("Incident Replay HTTP smoke test passed")
