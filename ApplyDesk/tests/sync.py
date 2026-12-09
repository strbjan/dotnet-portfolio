"""Private inbox import through the running ApplyDesk HTTP app; synthetic only."""
import hashlib
import json
from pathlib import Path
import tempfile
import time
from smoke import request, start, stop

def row(key, **overrides):
    return dict(eventId=hashlib.sha256(key.encode()).hexdigest(), kind="application-confirmed",
                company="Demo GmbH", title="IT Support", location="Wien",
                appliedAt="2026-03-04T15:22:00+01:00") | overrides

def put(folder, events=None, raw=None):
    temporary = folder / "next.json"
    temporary.write_text(raw if raw is not None else json.dumps(dict(version=1, events=events)))
    temporary.replace(folder / "sync-inbox.json")

def main():
    with tempfile.TemporaryDirectory() as work, tempfile.TemporaryFile(mode="w+") as log:
        folder = Path(work)
        process = start(work, log)
        try:
            assert b"Lokaler Bewerbungsimport" in request("/")
            assert request("/api/sync/status")["state"] == "waiting"
            original = dict(company="Demo GmbH", title="IT Support", status="interview",
                            notes="Unverändert lassen.")
            manual = request("/api/jobs","POST",original,expected=201)
            fresh = row("confirmation-new", title="C# Developer")
            dup = row("confirmation-dup", company="  DEMO　GmbH  ", title="IT  Support")
            put(folder,[fresh,dup])
            response = request("/api/sync/check","POST")
            assert (response["state"],response["added"],response["duplicateCount"]) == ("ready",1,1), response
            jobs = request("/api/jobs")
            imported = next(x for x in jobs if x["title"]=="C# Developer")
            assert imported["status"]=="applied"
            assert imported["history"][0]["at"]==fresh["appliedAt"]
            assert request("/api/jobs/"+manual["id"]) == manual
            assert len(jobs)==2
            request("/api/sync/check","POST",expected=403,extra={"Origin":"https://example.com"})
            assert len(request("/api/jobs")) == 2

            put(folder,[row("wrong-kind",title="Never inserted",kind="job-alert")])
            assert request("/api/sync/check","POST")["state"]=="error"
            assert len(request("/api/jobs"))==2
            put(folder,[row("leak",title="No body",body="private example")])
            assert request("/api/sync/check","POST")["state"]=="error"
            put(folder,raw="{broken")
            assert request("/api/sync/check","POST")["state"]=="error"
            put(folder,raw=" "*(256*1024+1))
            assert request("/api/sync/check","POST")["state"]=="error"
            put(folder,[fresh,fresh])
            assert request("/api/sync/check","POST")["state"]=="error"

            # A different batch is picked up by the running app without a manual check.
            second = row("background-fresh",title="Test Engineer")
            put(folder,[fresh,dup,second])
            deadline=time.monotonic()+22
            while time.monotonic()<deadline and len(request("/api/jobs"))!=3:
                time.sleep(.25)
            assert len(request("/api/jobs"))==3,request("/api/sync/status")
            request("/api/jobs/"+imported["id"],"DELETE",expected=204)
        finally:
            stop(process)
        process=start(work,log)
        try:
            assert len(request("/api/jobs"))==2
            # Replacing the input and repeating the old ID can't resurrect a deleted job.
            put(folder,[fresh,dup])
            assert request("/api/sync/check","POST")["added"]==0
            assert len(request("/api/jobs"))==2
        finally:
            stop(process)
    print("ApplyDesk local inbox smoke test passed.")

if __name__=="__main__":
    main()
