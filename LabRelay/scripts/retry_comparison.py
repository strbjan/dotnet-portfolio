#!/usr/bin/env python3
"""Measure the same lost-ACK delivery against two *local* receipt policies.

The append-only control is compiled in an isolated temp directory, never
enabled in the real service. Output contains only synthetic receipt metadata.
"""
import json
import os
from pathlib import Path
import shutil
import socket
import sqlite3
import subprocess
import sys
import tempfile
import time
from urllib.request import Request, urlopen

ROOT = Path(__file__).resolve().parents[1]
DOTNET = os.environ.get("DOTNET", "dotnet")
KEY = "demo-lab-a1b2c3d4"


def address():
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        return f"http://127.0.0.1:{sock.getsockname()[1]}"


def request(base, route, post=False):
    req = Request(base + route, data=b"{}" if post else None,
                  headers={"Content-Type": "application/json"})
    with urlopen(req, timeout=3) as response:
        payload = response.read()
        return json.loads(payload) if payload else None


def wait(fn):
    deadline = time.monotonic() + 16
    while time.monotonic() < deadline:
        try:
            if value := fn():
                return value
        except (OSError, sqlite3.Error):
            pass
        time.sleep(.06)
    raise AssertionError(f"Timed out: {fn}")


def build(folder):
    subprocess.run([DOTNET, "build", "--nologo"], cwd=folder, check=True)
    return folder / "bin/Debug/net10.0/LabRelay.dll"


def build_control(folder):
    folder.mkdir()
    for source in [ROOT / "LabRelay.csproj", *ROOT.glob("*.cs")]:
        shutil.copy(source, folder)
    receiver = folder / "Practice.cs"
    source = receiver.read_text()
    # Remove both durable uniqueness constraints and the duplicate check from
    # the isolated control only. Keep the validation, payload and commit/ACK
    # boundary identical. Fail loudly if Practice.cs changed underneath us.
    for original, replacement in [
        ("message_id TEXT PRIMARY KEY", "message_id TEXT NOT NULL"),
        ("report TEXT NOT NULL,\n              UNIQUE(report_key,revision)", "report TEXT NOT NULL"),
    ]:
        assert source.count(original) == 1, original
        source = source.replace(original, replacement)
    begin = source.index("        string? knownId=")
    end = source.index('        Db.Exec(db,tx,"""\n            INSERT INTO practice_inbox', begin)
    assert 'return new("already-applied");' in source[begin:end]
    receiver.write_text(source[:begin] + source[end:])
    return build(folder)


def experiment(work, lab_bin, practice_bin):
    work.mkdir()
    lab, practice = address(), address()
    procs = []
    for role, base, binary in [("practice", practice, practice_bin), ("lab", lab, lab_bin)]:
        procs.append(subprocess.Popen([DOTNET, str(binary), "--urls", base], cwd=ROOT,
            stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, env={
                **os.environ, "LABRELAY_ROLE": role, "LABRELAY_DB": str(work / (role + ".db")),
                "LABRELAY_PRACTICE_URL": practice + "/",
            }))
    try:
        for base in (practice, lab):
            wait(lambda: request(base, "/health"))
        request(lab, "/api/transport/fault/drop-next-ack", True)
        request(lab, "/api/transport/scenarios/a1b2c3d4/final", True)

        def observe(expected):
            snapshot = request(lab, "/api/transport")["lab"]
            row = next((r for r in snapshot["messages"] if r["reportKey"] == KEY), None)
            if not row or row["state"] != expected:
                return None
            with sqlite3.connect(work / "practice.db") as db:
                saved = db.execute(
                    "SELECT message_id,duplicate_acks FROM practice_inbox WHERE report_key=? AND revision=1 ORDER BY rowid",
                    (KEY,),
                ).fetchall()
            outcomes = [a["outcome"] for a in snapshot["attempts"] if a["messageId"] == row["messageId"]]
            assert all(key == row["messageId"] for key, _ in saved)
            return dict(messageId=row["messageId"], state=row["state"], attempts=row["attempts"],
                        lastOutcome=outcomes[0], saved=len(saved), duplicateAcks=sum(a for _, a in saved))

        lost = wait(lambda: observe("retry"))
        assert (lost["attempts"], lost["lastOutcome"], lost["saved"]) == (1, "ack-timeout", 1), lost
        request(lab, "/api/transport/retry/" + lost["messageId"], True)
        # Re-open SQLite on both observations; data are committed, not transient counters.
        done = wait(lambda: observe("delivered"))
        assert done["messageId"] == lost["messageId"] and done["attempts"] == 2, done
        return [lost, done]
    finally:
        for process in reversed(procs):
            process.terminate()
            try:
                process.wait(timeout=5)
            except subprocess.TimeoutExpired:
                process.kill()
                process.wait()


if __name__ == "__main__":
    with tempfile.TemporaryDirectory() as temp:
        t = Path(temp)
        app = build(ROOT)
        control = build_control(t / "control-build")
        tracked = experiment(t / "tracked", app, app)
        append = experiment(t / "append", app, control)
        assert tracked[0] == append[0]
        assert (tracked[1]["lastOutcome"], tracked[1]["saved"], tracked[1]["duplicateAcks"]) == ("already-applied", 1, 1)
        assert (append[1]["lastOutcome"], append[1]["saved"], append[1]["duplicateAcks"]) == ("applied", 2, 0)
        proof = dict(reportKey=KEY, protected=tracked, appendOnlyControl=append)
        Path(sys.argv[1]).write_text(json.dumps(proof, indent=2) + "\n")
        print("PASS: same ID, same dropped ACK, two attempts, SQLite holds 1 protected vs 2 append-only rows.")
