"""Run HTTP checks against a temporary local Crate Index instance (.NET build required)."""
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
    headers = {"X-Crate-Index": "1", **(extra or {})}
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
    process = subprocess.Popen(command, env={**os.environ, "Vinyl__DataDir": directory},
                               stdout=log, stderr=subprocess.STDOUT)
    for _ in range(120):
        if process.poll() is not None:
            break
        try:
            request("/api/records")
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
    record = dict(title="Soul & Dust", artist="Fiktiver Artist", format="LP", art="sun", budget=5600)
    offer = dict(seller="Beispiel", grade="NM", price=3998, shipping=2, url="https://example.com/vinyl")
    with tempfile.TemporaryDirectory() as directory, tempfile.TemporaryFile(mode="w+") as log:
        process = start(directory, log)
        try:
            assert b"Crate Index" in request("/")
            assert request("/api/records") == []
            request("/api/demo", "POST", expected=403, extra={"Origin": "https://example.org"})
            request("/api/demo", "POST", expected=403, extra={"X-Crate-Index": "0"})
            request("/api/records", "POST", {**record, "title": ""}, expected=400)
            request("/api/records", "POST", {**record, "budget": 0}, expected=400)
            obj = request("/api/records", "POST", record, expected=201)
            path = "/api/records/" + obj["id"]
            offers = path + "/offers"
            request("/api/demo", "POST", expected=409)
            request(offers, "POST", {**offer, "shipping": -1}, expected=400)
            request(offers, "POST", {**offer, "url": "javascript:alert(1)"}, expected=400)
            created = request(offers, "POST", offer)
            assert created["total"] == 4000
            path_offer = offers + "/" + created["id"]
            request(path_offer, "PUT", {**offer, "shipping": 390}, expected=204)
            request(path, "PUT", {**record, "budget": 5800}, expected=204)
            updated, = request("/api/records")
            assert updated["budget"] == 5800 and updated["offers"][0]["total"] == 4388
        finally:
            stop(process)
        process = start(directory, log)
        try:
            assert request("/api/records") == [updated]
            request(path_offer, "DELETE", expected=204)
            request(path_offer, "DELETE", expected=404)
            request(path, "DELETE", expected=204)
            request("/api/demo", "POST")
            demo_records = request("/api/records")
            assert len(demo_records) == 4 and len(demo_records[0]["offers"]) == 3
            assert demo_records[0]["offers"][0]["total"] == 5090
            snapshot = request("/api/records")
            header = "Catalog#,Artist,Title,Label,Format,Rating,Released,release_id,CollectionFolder,Date Added,Purchase Month"
            csv = header + '\nAA-001,"Test, Band","Signal, Side A",Example,"Vinyl, LP",5,1998,90001,Test,2025-03-16,2024-12'
            csv += '\nBB-001,Night Register,Quiet Press,Example,LP,0,2023,,Test,2025-02-13,'
            csv += '\nAA-001,"Test, Band","Signal, Side A",Example,"Vinyl, LP",5,1998,90001,Test,2025-03-16,'
            request("/api/collection/import", "POST", {"csv": csv}, expected=403, extra={"Origin": "https://example.org"})
            result = request("/api/collection/import", "POST", {"csv": csv})
            assert result == dict(added=2, updated=0, unchanged=0, duplicates=1, total=2)
            result = request("/api/collection/import", "POST", {"csv": csv})
            assert result["added"] == 0 and result["unchanged"] == 2
            own = request("/api/collection")
            assert own[0]["artist"] == "Test, Band" and own[0]["purchaseMonth"] == "2024-12"
            assert own[1]["purchaseMonth"] == "", "Discogs date added is not purchase date"
            month_edit = header + '\nAA-001,"Test, Band","Signal, Side A",Example,"Vinyl, LP",5,1998,90001,Test,2025-03-16,2025-01'
            result = request("/api/collection/import", "POST", {"csv": month_edit})
            assert result["updated"] == 1
            invalid = month_edit.replace("2025-01", "2025-19")
            request("/api/collection/import", "POST", {"csv": invalid}, expected=400)
            assert request("/api/collection")[0]["purchaseMonth"] == "2025-01"
            request("/api/collection", "DELETE", expected=204)
            assert request("/api/collection") == []
            assert request("/api/records") == snapshot
        finally:
            stop(process)
    print("Crate Index HTTP smoke test passed.")


if __name__ == "__main__":
    main()
