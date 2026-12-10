"""Verify local job suggestions and confirmed-application transitions through HTTP."""
import hashlib
import json
from pathlib import Path
import tempfile
from smoke import request, start, stop

AT = "2026-03-04T15:22:00+01:00"

def id_for(value):
    return hashlib.sha256(value.encode()).hexdigest()

def suggestion(key, title, *, company="Demo GmbH", url=None):
    return dict(eventId=id_for(key), kind="job-suggestion", company=company, title=title,
                location="Wien", url=url or "https://example.com/careers/" + key,
                summary="€ 3.400 brutto · hybrid", discoveredAt=AT)

def confirm(key, title, *, company="Demo GmbH", url=None):
    evt = dict(eventId=id_for(key), kind="application-confirmed", company=company, title=title, appliedAt=AT)
    return dict(evt,url=url) if url else evt

def put(folder, events, version=2):
    temp = folder / "next.json"
    temp.write_text(json.dumps(dict(version=version, events=events)))
    temp.replace(folder / "sync-inbox.json")
    return request("/api/sync/check","POST")

def by_title(title):
    return next(x for x in request("/api/jobs") if x["title"]==title)

def main():
    with tempfile.TemporaryDirectory() as work, tempfile.TemporaryFile(mode="w+") as log:
        folder = Path(work)
        process = start(work, log)
        try:
            a = suggestion("suggestion-a","Softwareentwickler")
            b = suggestion("suggestion-b","Technischer Kundenservice")
            c = suggestion("suggestion-c","Anwendungstest")
            response = put(folder,[a,b,c])
            assert (response["state"],response["added"],response["updated"])==("ready",3,0),response
            assert all(x["status"]=="saved" and x["importSource"]=="suggestion" for x in request("/api/jobs"))
            saved = by_title(a["title"])
            assert saved["url"]==a["url"] and saved["notes"]==a["summary"] and saved["history"][0]["at"]==AT

            # Different source event, title and employer, but same direct ad plus tracking query.
            d = suggestion("suggestion-d","Anderer Titel",company="Alternative GmbH",url=a["url"]+"?utm_source=news")
            same_title = suggestion("suggestion-title"," SOFTWAREENTWICKLER ",company="demo gmbh")
            response = put(folder,[d,same_title])
            assert response["duplicateCount"]==2 and response["added"]==0

            # Manually edited saved item retains notes, salary, URL, follow-up, and history on confirmation.
            path = "/api/jobs/" + saved["id"]
            edit = dict(company=saved["company"],title=saved["title"],url=saved["url"],
                        status="saved",notes="Behalten",salary=50000,followUp="2027-01-03")
            request(path,"PUT",edit)
            response = put(folder,[confirm("mail-a",a["title"])],version=1)
            assert response["updated"]==1 and response["added"]==0
            promoted = request(path)
            assert promoted["status"]=="applied" and promoted["notes"]=="Behalten" and promoted["salary"]==50000
            assert promoted["followUp"]=="2027-01-03" and promoted["url"]==a["url"] and promoted["history"][-1]["at"]==AT

            # Job application itself is manual. Mark-only endpoint cannot start from rejected state.
            b_saved = by_title(b["title"])
            b_path = "/api/jobs/"+b_saved["id"]
            request(b_path+"/applied","POST",expected=403,extra={"Origin":"https://evil.example"})
            marked = request(b_path+"/applied","POST")
            assert marked["status"]=="applied" and marked["notes"]==b_saved["notes"]
            assert request(b_path+"/applied","POST")["history"]==marked["history"]
            c_saved = by_title(c["title"])
            c_path = "/api/jobs/"+c_saved["id"]
            c_edit = dict(company=c["company"],title=c["title"],status="closed",notes="Nicht bewerben.")
            request(c_path,"PUT",c_edit)
            response = put(folder,[confirm("mail-c",c["title"],url=c["url"]),suggestion("resuggest-c",c["title"])])
            assert response["duplicateCount"]==2 and response["updated"]==response["added"]==0
            assert request(c_path)["status"]=="closed" and request(c_path)["notes"]=="Nicht bewerben."
            request(c_path+"/applied","POST",expected=409)
            request(c_path,"PUT",dict(c_edit,status="saved"))
            response = put(folder,[confirm("mail-c-2",c["title"])])
            assert response["duplicateCount"]==1 and by_title(c["title"])["status"]=="saved"

            # Mixed update may arrive with confirmation before suggestion in the producer's array.
            mixed = suggestion("suggestion-mixed","Koordinator")
            response = put(folder,[confirm("mail-mixed",mixed["title"]),mixed])
            assert response["updated"]==1 and response["added"]==1
            assert by_title(mixed["title"])["status"]=="applied"
            bad = suggestion("unsafe","Private Link",url="http://example.com/unsafe")
            assert put(folder,[bad])["state"]=="error"
            assert put(folder,[a],version=1)["state"]=="error"
            request(b_path,"DELETE",expected=204)
            assert put(folder,[b])["state"]=="ready"
        finally:
            stop(process)
        process=start(work,log)
        try:
            assert len(request("/api/jobs"))==3
            assert put(folder,[b])["added"]==0 and len(request("/api/jobs"))==3
        finally:
            stop(process)
    print("ApplyDesk job suggestion/confirmation smoke test passed.")

if __name__=="__main__":
    main()
