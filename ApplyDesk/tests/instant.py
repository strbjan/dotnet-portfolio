"""Exercises immediate fit in a disposable local board. No live jobs unless requested."""
import os
import tempfile
from smoke import request, start, stop
from urllib.request import urlopen, Request
import json
from urllib.error import HTTPError

TEXT = """Ihre Aufgaben
Moderne Backend-Software entwickeln und pflegen, Zusammenarbeit im Team.
Ihr Profil
Entwicklung mit C# und .NET im Projektalltag.
Praxis mit SQL Server und Git sind von Vorteil.
Angular ist ein Plus.
Unser Angebot
Homeoffice nach der Einschulung."""
with tempfile.TemporaryDirectory() as work, tempfile.TemporaryFile(mode="w+") as log:
    p = start(work, log)
    try:
        assert b"Jetzt analysieren" in request("/app.js")
        assert request("/api/ratings/profile") == {"skills":"","locations":""}
        job = request("/api/jobs","POST",dict(company="Test",title="Backend Developer",
                      location="Zell am See",status="saved",url="https://example.com/job",notes="Privat"),expected=201)
        route = f"/api/jobs/{job['id']}"
        request(route + "/analyze","POST",{"text":TEXT},expected=400) # no profile
        request("/api/ratings/profile","PUT",{"skills":"C#, .NET, SQL, Git", "locations":"Wien, Baden"})
        request(route + "/analyze","POST",{"text":""},expected=400) # unsupported site
        request(route + "/analyze","POST",{"text":TEXT},expected=403,extra={"Origin":"https://example.com"})
        fit=request(route+"/analyze","POST",{"text":TEXT})
        assert fit["fitStars"] == 3 and fit["source"]=="instant" and "Homeoffice" in fit["summary"],fit
        saved=request(route)
        assert saved["assessment"] == fit and saved["notes"] == "Privat" and saved["status"]=="saved"
        assert request("/api/ratings/status")["requestable"] == 1
        if os.getenv("INSTANT_LIVE")=="1":
            observed=request("/api/jobs","POST",dict(company="IVM",title="Backend Developer",location="Wien",
                             status="saved",url="https://www.karriere.at/jobs/7904471"),expected=201)
            from smoke import BASE
            req=Request(BASE+f"/api/jobs/{observed['id']}/analyze",method="POST",
                        data=b'{"text":""}',headers={"X-ApplyDesk":"1","Content-Type":"application/json"})
            try:
                with urlopen(req,timeout=10) as res:
                    live=json.load(res)
                    assert live["fitStars"] and live["requirements"],live
                    print("Verified current karriere.at extraction and scoring.")
            except HTTPError as exc:
                raise RuntimeError(exc.read().decode()) from exc
    finally:
        stop(p)
print("ApplyDesk instant-fit checks passed.")
