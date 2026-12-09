"""Run HTTP checks against a temporary local Crate Index instance (.NET build required)."""
import json
import os
from pathlib import Path
import socket
import struct
import subprocess
import zlib
import tempfile
import time
from urllib.error import HTTPError, URLError
from urllib.request import Request, urlopen
from urllib.parse import quote

ROOT = Path(__file__).resolve().parents[1]
with socket.socket() as sock:
    sock.bind(("127.0.0.1", 0))
    BASE = f"http://127.0.0.1:{sock.getsockname()[1]}"


def request(path, method="GET", body=None, expected=200, extra=None):
    headers = {"X-Crate-Index": "1", **(extra or {})}
    data = None
    if body is not None:
        if isinstance(body, bytes):
            data = body
            headers.setdefault("Content-Type", "application/octet-stream")
        else:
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



def png(red=38, green=88, blue=123):
    """A synthetic 1x1 PNG, built without outside data or dependencies."""
    def chunk(tag, data):
        return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", zlib.crc32(tag + data))
    return (b"\x89PNG\r\n\x1a\n"
            + chunk(b"IHDR", struct.pack(">IIBBBBB", 1, 1, 8, 2, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress(bytes([0, red, green, blue])))
            + chunk(b"IEND", b""))

def main():
    record = dict(title="Soul & Dust", artist="Fiktiver Artist", format="LP", art="sun", budget=5600)
    offer = dict(seller="Beispiel", grade="NM", price=3998, shipping=2, url="https://example.com/vinyl")
    with tempfile.TemporaryDirectory() as directory, tempfile.TemporaryFile(mode="w+") as log:
        process = start(directory, log)
        try:
            assert b"Crate Index" in request("/")
            assert request("/api/records") == []
            request("/api/wishlist-albums/search", "POST", {"title": ""}, expected=400)
            request("/api/wishlist-albums/search", "POST", {"title": "Modal Soul"}, expected=403,
                    extra={"Origin": "https://example.org"})
            request("/api/wishlist-albums/00000000-0000-0000-0000-000000000001/cover", expected=404)
            request("/api/records", "POST", {**record, "albumPick": "00000000-0000-0000-0000-000000000001"}, expected=400)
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
            assert all(row["isDemo"] for row in demo_records)
            demo_lookup = "/api/records/" + demo_records[0]["id"] + "/cover/resolve"
            assert request(demo_lookup, "POST") == {"status": "demo"}
            request(demo_lookup, "POST", expected=403, extra={"Origin": "https://example.org"})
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
            cover = "/api/collection/" + quote(own[0]["key"], safe="") + "/cover"
            request(cover, expected=404)
            request(cover, "POST", b"<svg xmlns='http://www.w3.org/2000/svg'/>", expected=400)
            request(cover, "POST", png(), expected=403, extra={"Origin": "https://example.org"})
            request("/api/collection/missing/cover", "POST", png(), expected=404)
            request(cover, "POST", png() + b"0" * (5 * 1024 * 1024), expected=400)
            oversized_dimensions = png()[:16] + struct.pack(">I", 6001) + png()[20:]
            request(cover, "POST", oversized_dimensions, expected=400)
            request(cover, "POST", png(), expected=204)
            assert request("/api/collection/cover-preferences") == {"autoAfterImport": False}
            request("/api/collection/cover-preferences", "PUT", {"autoAfterImport": True}, expected=403,
                    extra={"Origin": "https://example.org"})
            request("/api/collection/cover-preferences", "PUT", {}, expected=400)
            assert request("/api/collection/cover-preferences", "PUT", {"autoAfterImport": True}) == {"autoAfterImport": True}
            assert request("/api/collection")[0]["hasCover"]
            assert request(cover + "/resolve", "POST") == {"status": "cached"}
            request("/api/collection/missing/cover/resolve", "POST", expected=404)
            request(cover + "/resolve", "POST", expected=403, extra={"Origin": "https://example.org"})
            assert request(cover) == png()
            with urlopen(BASE + cover, timeout=3) as image:
                assert image.headers.get_content_type() == "image/png"
                assert image.headers.get("X-Content-Type-Options") == "nosniff"
                assert image.headers.get("Cache-Control") == "no-store"
            assert len(list((Path(directory) / "covers").glob("*.cover"))) == 1
            changed_cover = png(211, 131, 79)
            request(cover, "POST", changed_cover, expected=204)
            assert request(cover) == changed_cover
            month_edit = header + '\nAA-001,"Test, Band","Signal, Side A",Example,"Vinyl, LP",5,1998,90001,Test,2025-03-16,2025-01'
            result = request("/api/collection/import", "POST", {"csv": month_edit})
            assert result["updated"] == 1
            invalid = month_edit.replace("2025-01", "2025-19")
            request("/api/collection/import", "POST", {"csv": invalid}, expected=400)
            assert request("/api/collection")[0]["purchaseMonth"] == "2025-01"
            assert request(cover) == changed_cover, "Import never clears a saved cover"
            request(cover, "DELETE", expected=204)
            request(cover, expected=404)
            assert request("/api/collection")[0]["purchaseMonth"] == "2025-01"
            request(cover, "POST", png(), expected=204)
            add = "/api/collection/manual"
            manual = {"artist":"Fictional Artist", "title":"Manual Collection Entry", "format":"2×LP",
                      "catalog":"FIC-001", "purchaseMonth":"2023-10"}
            request(add, "POST", manual, expected=403, extra={"Origin": "https://example.org"})
            request(add, "POST", {**manual, "purchaseMonth":"2023-13"}, expected=400)
            row = request(add, "POST", manual, expected=201)
            assert row["key"].startswith("manual:") and row["releaseId"] == "" and row["purchaseMonth"] == "2023-10"
            request(add, "POST", {**manual, "purchaseMonth":"2024-01"}, expected=409)
            assert next(item for item in request("/api/collection") if item["key"] == row["key"])["purchaseMonth"] == "2023-10"
            request(add, "POST", {"artist":"Test, Band","title":"Signal, Side A"}, expected=409)
            alternate = request(add, "POST", {**manual, "catalog":"FIC-002","purchaseMonth":""}, expected=201)
            assert alternate["purchaseMonth"] == "" and alternate["key"] != row["key"]
            assert request("/api/records") == snapshot
            request("/api/collection", "DELETE", expected=204)
            assert not list((Path(directory) / "covers").glob("*.cover"))
            assert request("/api/collection") == []
            assert request("/api/records") == snapshot
        finally:
            stop(process)
        process = start(directory, log)
        try:
            assert request("/api/collection/cover-preferences") == {"autoAfterImport": True}
        finally:
            stop(process)
    print("Crate Index HTTP smoke test passed.")


if __name__ == "__main__":
    main()
