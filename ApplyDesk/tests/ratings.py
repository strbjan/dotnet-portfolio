"""Private assessment request/response round-trip through the app; synthetic only."""
from pathlib import Path
import tempfile
import json
import time
from smoke import request, start, stop
from suggestions import suggestion, put

def send(folder, filename, data):
    tmp=folder/(filename+".tmp")
    tmp.write_text(json.dumps(data))
    tmp.replace(folder/filename)

def main():
    with tempfile.TemporaryDirectory() as work, tempfile.TemporaryFile(mode="w+") as log:
        folder=Path(work)
        pinned=suggestion("source-bootstrap","Fiktiver vorhandener Vorschlag")
        def reply(items):
            send(folder,"rating-responses.json",{"version":1,"responses":items})
        reply([dict(sourceEventId=pinned["eventId"],url=pinned["url"],fitStars=5,requirements=["fiktiv"])])
        send(folder,"sync-inbox.json",{"version":2,"events":[pinned]})
        process=start(work,log)
        try:
            assert b"Bewertungen anfragen" in request("/")
            assert "Rückmeldungen sind nicht sofort".encode() in request("/app.js")
            deadline=time.monotonic()+22
            while time.monotonic()<deadline and request("/api/jobs")[0]["assessment"]["fitStars"]!=5:
                time.sleep(.25)
            assert request("/api/jobs")[0]["assessment"]["fitStars"]==5
            manual=dict(company="Fiktives Unternehmen",title="Testrolle",location="Wien",
                        status="saved",url="https://example.com/jobs/manual",notes="Nein, nicht ausleiten.")
            row=request("/api/jobs","POST",manual,expected=201)
            request("/api/jobs","POST",dict(manual,status="applied",title="Nicht anfragen"),expected=201)
            request("/api/jobs","POST",dict(manual,url="",title="Ohne Link"),expected=201)
            poor=suggestion("new-candidate","Fiktiver Tipp")
            assert put(folder,[pinned,poor])["state"]=="ready"

            assert not (folder/"rating-requests.json").exists(), "no read/poll might enqueue"
            status=request("/api/ratings/status")
            assert status["requestable"]==2 and status["pending"]==0,status
            request("/api/ratings/request","POST",expected=403,extra={"Origin":"https://example.com"})
            assert not (folder/"rating-requests.json").exists()
            status=request("/api/ratings/request","POST")
            assert status["newlyQueued"]==2 and status["pending"]==2,status
            spool=folder/"rating-requests.json"
            original=spool.read_bytes()
            rows=json.loads(original)["requests"]
            assert len(rows)==2 and len({r["requestId"] for r in rows})==2
            assert all(set(r)=={"requestId","jobId","company","title","location","url","requestedAt"} for r in rows)
            assert all(r["title"] in (row["title"],poor["title"]) for r in rows)
            assert b"nicht ausleiten" not in original
            assert request("/api/ratings/request","POST")["newlyQueued"]==0
            assert spool.read_bytes()==original

            queued=next(r for r in rows if r["jobId"]==row["id"])
            example=dict(jobId=queued["jobId"],requestId=queued["requestId"],url=queued["url"],
                         fitStars=4,fitReason="Fiktive Begründung",strengths=["Fiktive Stärke"])
            # Wrong request binding and odd URL must not alter manual job. Valid response replaces it atomically.
            reply([dict(example,url="https://example.com/jobs/wrong")])
            assert request("/api/jobs/"+row["id"])["assessment"] is None
            previous=request("/api/ratings/status")["latestApplied"]
            reply([example])
            deadline=time.monotonic()+22
            while time.monotonic()<deadline and request("/api/ratings/status")["latestApplied"]==previous:
                time.sleep(.25)
            updated=request("/api/jobs/"+row["id"])
            assert updated["assessment"]["fitStars"]==4 and updated["assessment"]["strengths"]==["Fiktive Stärke"]
            assert updated["status"]=="saved" and updated["notes"]==manual["notes"] and updated["id"]==row["id"]
            assert request("/api/ratings/status")["pending"]==1
            assert spool.read_bytes()==original,"responses must not rewrite the outbound queue"
        finally:
            stop(process)
        reply([dict(example,fitStars=1)])
        process=start(work,log)
        try:
            assert request("/api/jobs/"+row["id"])["assessment"]["fitStars"]==4,"replay must not overwrite final score"
        finally:
            stop(process)
    print("ApplyDesk private ratings: bootstrapped and requested assessments, guarded enqueue, exact matching, and replay passed.")

if __name__=="__main__":
    main()
