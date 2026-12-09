#!/usr/bin/env python3
"""Dependency-free integration tests against the real loopback ASP.NET API."""
import copy
import json
import os
import pathlib
import socket
import subprocess
import tempfile
import time
import urllib.error
import urllib.request
from concurrent.futures import ThreadPoolExecutor

PROJECT = pathlib.Path(__file__).resolve().parents[1]
DOTNET = os.environ.get("DOTNET", "dotnet")
with socket.socket() as sock:
    sock.bind(("127.0.0.1", 0))
    BASE = f"http://127.0.0.1:{sock.getsockname()[1]}"
subprocess.run([DOTNET, "build", "--nologo"], cwd=PROJECT, check=True)

def request(route, payload=None, ctype="application/json"):
    body = None if payload is None else payload if isinstance(payload, bytes) else json.dumps(payload).encode()
    req = urllib.request.Request(BASE + route, data=body, headers={"Content-Type": ctype})
    try:
        response = urllib.request.urlopen(req, timeout=4)
    except urllib.error.HTTPError as ex:
        response = ex
    with response:
        raw = response.read()
        return response.code, json.loads(raw) if raw and "json" in response.headers.get("Content-Type","") else raw

def start(journal):
    process = subprocess.Popen([DOTNET, str(PROJECT/"bin/Debug/net10.0/LabRelay.dll"), "--urls", BASE],
                               cwd=PROJECT, env={**os.environ,"LABRELAY_DB":str(journal),"LABRELAY_PRACTICE_URL":"http://127.0.0.1:1/","LABRELAY_ROLE":"lab"},
                               stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    for _ in range(60):
        try:
            if request("/api/inbox")[0] == 200:
                return process
        except OSError:
            pass
        if process.poll() is not None:
            raise RuntimeError("LabRelay exited before accepting connections")
        time.sleep(.10)
    process.terminate()
    process.wait(timeout=8)
    raise RuntimeError("LabRelay did not start")

def stop(p):
    p.terminate()
    p.wait(timeout=8)

with tempfile.TemporaryDirectory() as tmp:
    journal = pathlib.Path(tmp)/"lab.db"
    app = start(journal)
    def run(name, code, outcome, expected_issue=None):
        status, receipt = request("/api/fixtures/"+name,{})
        assert (status,receipt["outcome"]) == (code,outcome),(name,status,receipt)
        if expected_issue:
            assert receipt["issues"][0]["code"] == expected_issue,(name,receipt)
        return receipt

    try:
        assert b"Laboratory inbox" in request("/")[1]
        run("corrected",422,"rejected","missing-original")
        original=run("final",201,"accepted")
        assert original["revision"]==1
        duplicate=run("duplicate",200,"duplicate")
        assert duplicate["relatedSequence"]==original["sequence"] and duplicate["revision"]==1
        run("broken",422,"rejected","missing-observation")
        run("mismatch",422,"rejected","subject-mismatch")
        run("stale",422,"rejected","stale-correction")
        correction=run("corrected",200,"corrected")
        assert correction["revision"]==2 and correction["relatedSequence"]==original["sequence"]
        assert correction["report"]["results"][0]["value"]==44.7
        replay=run("duplicate",200,"duplicate")
        assert replay["relatedSequence"]==original["sequence"]
        run("invalid-json",422,"rejected","malformed-json")
        original_payload=json.loads(request("/api/fixtures/final")[1])
        conflict=copy.deepcopy(original_payload)
        conflict["entry"][1]["resource"]["valueQuantity"]["value"]=77
        assert request("/api/reports",conflict,"application/fhir+json")[1]["issues"][0]["code"]=="identifier-conflict"
        invalid=copy.deepcopy(original_payload)
        invalid["entry"][0]["resource"]["subject"]["reference"]="Patient/not-a-demo"
        assert request("/api/reports",invalid)[1]["issues"][0]["code"]=="synthetic-subject"
        assert request("/api/reports",b"x"*65_537)[0]==413
        assert request("/api/demo/reset",b"x","text/plain")[0]==415
        _,state = request("/api/inbox")
        assert state["active"][0]["revision"]==2 and len(state["active"])==1
        assert b"not-a-demo" not in journal.read_bytes()
    finally:
        stop(app)

    app = start(journal)
    try:
        assert request("/api/inbox")[1] == state,"Journal did not survive process restart"
        assert request("/api/demo/reset",{})[0]==204
        with ThreadPoolExecutor(max_workers=8) as pool:
            outcomes=list(pool.map(lambda _:request("/api/fixtures/final",{})[1]["outcome"],range(8)))
        assert outcomes.count("accepted")==1 and outcomes.count("duplicate")==7
        assert sorted(e["sequence"] for e in request("/api/inbox")[1]["events"])==list(range(1,9))
    finally:
        stop(app)
print("PASS: bundle validation, semantic retry, reference/subject checks, corrections, stale/conflict handling, restart, concurrent retry.")
