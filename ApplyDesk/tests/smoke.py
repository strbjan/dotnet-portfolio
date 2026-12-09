"""Start ApplyDesk through dotnet CLI and exercise its HTTP API in a throwaway folder."""
import csv
import io
import json
import os
from pathlib import Path
import socket
import subprocess
import tempfile
import time
from urllib.error import HTTPError, URLError
from urllib.request import Request, urlopen

ROOT = Path(__file__).resolve().parents[1]
with socket.socket() as sock:
    sock.bind(("127.0.0.1", 0))
    BASE = f"http://127.0.0.1:{sock.getsockname()[1]}"


def request(path, method="GET", body=None, expected=200, extra=None):
    headers = {"X-ApplyDesk": "1", **(extra or {})}
    data = None
    if body is not None:
        data = json.dumps(body).encode()
        headers["Content-Type"] = "application/json"
    req = Request(BASE + path, data=data, headers=headers, method=method)
    try:
        resp = urlopen(req, timeout=3)
    except HTTPError as exc:
        resp = exc
    with resp:
        raw = resp.read()
        assert resp.code == expected, (method, path, resp.code, raw)
        if "json" in resp.headers.get("Content-Type", ""):
            return json.loads(raw)
        return raw


def start(directory, log):
    command = [os.environ.get("DOTNET", "dotnet"), "run", "--no-build",
               "--no-launch-profile", "--project", str(ROOT), "--", "--urls", BASE]
    process = subprocess.Popen(command, env={**os.environ, "ApplyDesk__DataDir": directory},
                               stdout=log, stderr=subprocess.STDOUT)
    for _ in range(120):
        if process.poll() is not None:
            break
        try:
            request("/api/jobs")
            return process
        except URLError:
            time.sleep(.25)
    stop(process)
    log.seek(0)
    raise RuntimeError(log.read())


def stop(process):
    if process.poll() is not None:
        return
    process.terminate()
    try:
        process.wait(timeout=10)
    except subprocess.TimeoutExpired:
        process.kill()
        process.wait()


def main():
    job = dict(company="=DEMO()", title='Dev; "C#"', location="Wien",
               status="saved", url="https://example.com/job", salary=48000,
               followUp="2027-01-03", notes="Zeile 1\nZeile 2")
    with tempfile.TemporaryDirectory() as directory, tempfile.TemporaryFile(mode="w+") as log:
        process = start(directory, log)
        try:
            assert b"Bewerbungsboard" in request("/")
            assert request("/api/jobs") == []
            request("/api/demo", "POST", expected=403, extra={"Origin": "https://example.com"})
            request("/api/demo", "POST", expected=403, extra={"X-ApplyDesk": "0"})
            request("/api/jobs", "POST", {**job, "url": "javascript:alert(1)"}, expected=400)
            request("/api/jobs", "POST", {**job, "company": " ", "status": "invalid"}, expected=400)
            created = request("/api/jobs", "POST", job, expected=201)
            path = "/api/jobs/" + created["id"]
            request("/api/demo", "POST", expected=409)
            assert request(path)["history"][0]["to"] == "saved"
            changed = request(path, "PUT", {**job, "status": "interview"})
            assert len(changed["history"]) == 2 and changed["history"][1]["from"] == "saved"
            assert len(request(path, "PUT", {**job, "status": "interview"})["history"]) == 2
            exported = request("/api/export.csv").decode("utf-8-sig")
            rows = list(csv.DictReader(io.StringIO(exported), delimiter=";"))
            assert rows[0]["Firma"] == "'=DEMO()" and rows[0]["Position"] == job["title"]
            assert rows[0]["Notizen"] == job["notes"]
        finally:
            stop(process)
        process = start(directory, log)
        try:
            assert request(path)["history"] == changed["history"] and request(path)["status"] == "interview"
            request(path, "DELETE", expected=204)
            request(path, expected=404)
            request("/api/demo", "POST")
            assert len(request("/api/jobs")) == 7
            request("/api/demo", "POST", expected=409)
        finally:
            stop(process)
    print("ApplyDesk HTTP smoke test passed.")


if __name__ == "__main__":
    main()
