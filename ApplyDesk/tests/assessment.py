"""Private assessment ingest and same-ID re-enrichment through ApplyDesk HTTP."""
from pathlib import Path
import tempfile
from smoke import request, start, stop
from suggestions import suggestion, confirm, put

def main():
    with tempfile.TemporaryDirectory() as work, tempfile.TemporaryFile(mode="w+") as log:
        folder = Path(work)
        process = start(work, log)
        try:
            html = request("/")
            assert b'aria-selected="true" aria-controls="new-panel"' in html
            assert b'Neueste zuerst' in html and b'Noch nicht bewertet' in html
            js = request("/app.js")
            assert b'Originalinserat' in js and 'keine Vorhersage einer Zusage'.encode() in js

            a = suggestion("assessment-a", "IT-Testrolle")
            b = suggestion("assessment-b", "Support-Testrolle")
            assert put(folder,[a,b])["added"] == 2
            jobs = {j["title"]:j for j in request("/api/jobs")}
            original = jobs[a["title"]]
            path = "/api/jobs/" + original["id"]
            edit = dict(company=original["company"],title=original["title"],location=original["location"],
                        status="saved",url=original["url"],notes="Private fiktive Notiz", salary=42000,
                        followUp="2027-01-03")
            request(path,"PUT",edit)
            enriched = dict(a,fitStars=4,fitReason="Passt fachlich.",
                            requirements=["Kenntnisse in SQL"],strengths=["Erste Praxis"],gaps=["Reiseanteil klären"])
            sync = put(folder,[enriched,b])
            assert (sync["added"],sync["enriched"],sync["state"]) == (0,1,"ready"),sync
            actual = request(path)
            assert actual["status"]=="saved" and actual["notes"]==edit["notes"] and actual["salary"]==42000
            assert actual["discoveredAt"]==a["discoveredAt"] and actual["followUp"]==edit["followUp"]
            assert actual["assessment"] == dict(summary=a["summary"],requirements=["Kenntnisse in SQL"],
                fitStars=4,fitReason="Passt fachlich.",strengths=["Erste Praxis"],gaps=["Reiseanteil klären"])

            assert request(path+"/applied","POST")["status"]=="applied"
            partial = dict(a,fitStars=5,discoveredAt="2026-03-05T15:22:00+01:00")
            assert put(folder,[partial])["enriched"]==1
            actual = request(path)
            assert actual["status"]=="applied" and actual["assessment"]["fitStars"]==5
            assert actual["assessment"]["requirements"]==enriched["requirements"]
            assert actual["discoveredAt"]==a["discoveredAt"]
            assert put(folder,[dict(partial,url="https://example.com/another-job")])["enriched"]==0
            assert put(folder,[dict(partial,fitStars=7)])["state"]=="error"
            assert put(folder,[dict(partial,requirements=[None])])["state"]=="error"
            assert put(folder,[dict(confirm("invalid-claim",b["title"]),fitStars=5)])["state"]=="error"
            request(path,"DELETE",expected=204)
            assert put(folder,[enriched])["added"]==0
            assert len(request("/api/jobs"))==1
        finally:
            stop(process)
        process=start(work,log)
        try:
            assert put(folder,[dict(enriched,fitReason="Neuer Versuch.")])["added"]==0
            assert len(request("/api/jobs"))==1
        finally:
            stop(process)
    print("ApplyDesk assessment import, safe background enrichment, and compatibility passed.")

if __name__=="__main__":
    main()
