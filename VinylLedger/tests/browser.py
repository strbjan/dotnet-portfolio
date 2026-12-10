"""Optional Chromium end-to-end check; requires pip install playwright."""
import os
import tempfile
from pathlib import Path
from playwright.sync_api import expect, sync_playwright
from smoke import BASE, png, request, start, stop


def main():
    with tempfile.TemporaryDirectory() as work, tempfile.TemporaryFile(mode="w+") as log:
        process = start(work, log)
        try:
            with sync_playwright() as playwright:
                browser = playwright.chromium.launch(executable_path=os.environ.get("CHROMIUM"))
                page = browser.new_page(viewport={"width": 1440, "height": 1250})
                page.set_default_timeout(5000)
                errors = []
                page.on("pageerror", lambda e: errors.append(str(e)))
                page.goto(BASE)
                page.get_by_role("button", name="Beispieldaten laden").click()
                expect(page.get_by_text("After Hours Transit", exact=True)).to_have_count(2)
                expect(page.locator(".total-cell .price")).to_contain_text("50,90")
                page.reload()
                expect(page.get_by_text("After Hours Transit", exact=True)).to_have_count(2)
                page.evaluate("document.fonts.ready")
                if screenshot := os.environ.get("CRATE_SCREENSHOT"):
                    page.screenshot(path=Path(screenshot), full_page=True)
                page.locator("#grade-filter").select_option("NM")
                expect(page.locator(".total-cell .price")).to_contain_text("60,80")
                expect(page.locator("tbody tr")).to_have_count(1)
                page.get_by_role("searchbox").fill("low end")
                expect(page.locator(".catalog-item")).to_have_count(1)
                page.get_by_role("button", name="Low End Frequency", exact=False).click()
                expect(page.get_by_role("heading", name="Low End Frequency")).to_be_visible()
                expect(page.locator(".total-cell .price")).to_contain_text("35,90")
                page.get_by_role("button", name="Platte hinzufügen", exact=False).click()
                page.locator('[name="title"]').fill("Test Tape")
                page.locator('[name="artist"]').fill("Kreis Ost")
                page.locator('[name="budget"]').fill("55,00")
                page.get_by_role("button", name="Speichern").click()
                expect(page.get_by_role("heading", name="Test Tape")).to_be_visible()
                page.get_by_role("button", name="Angebot hinzufügen").click()
                page.locator('[name="seller"]').fill("Test Store")
                page.locator('[name="grade"]').select_option("VG+")
                page.locator('[name="price"]').fill("48,70")
                page.locator('[name="shipping"]').fill("6.30")
                expect(page.locator("#offer-preview")).to_contain_text("Genau im Budget")
                page.get_by_role("button", name="Speichern").click()
                expect(page.locator(".total-cell .price")).to_contain_text("55,00")
                page.get_by_role("button", name="Angebot von Test Store bearbeiten").click()
                page.locator('[name="shipping"]').fill("7")
                page.get_by_role("button", name="Speichern").click()
                expect(page.locator(".delta")).to_contain_text("über Budget")
                page.get_by_role("button", name="Platte bearbeiten").click()
                page.locator('[name="budget"]').fill("70")
                page.get_by_role("button", name="Speichern").click()
                expect(page.locator(".delta")).to_contain_text("unter Budget")
                page.get_by_role("button", name="Angebot von Test Store bearbeiten").click()
                page.once("dialog", lambda confirm: confirm.accept())
                page.get_by_role("button", name="Löschen").click()
                expect(page.get_by_text("Noch keine Angebote.", exact=False)).to_be_visible()
                page.get_by_role("button", name="Platte bearbeiten").click()
                page.once("dialog", lambda confirm: confirm.accept())
                page.get_by_role("button", name="Löschen").click()
                expect(page.get_by_role("heading", name="Test Tape")).to_have_count(0)
                page.set_viewport_size({"width": 390, "height": 840})

                assert page.evaluate("document.documentElement.scrollWidth === document.documentElement.clientWidth"), page.evaluate(
                    "({ scroll: document.documentElement.scrollWidth, client: document.documentElement.clientWidth, inner: innerWidth, culprits: [...document.querySelectorAll('body *')].filter(e => e.getBoundingClientRect().right > document.documentElement.clientWidth && !e.closest('.table-wrap')).map(e=>[e.tagName,e.className,e.getBoundingClientRect().right]).slice(0,20) })")
                page.get_by_role("button", name="Sammlung", exact=True).click()
                expect(page.get_by_role("heading", name="Aus dem Regal.")).to_be_visible()
                page.get_by_text("Import, Cover und Verwaltung", exact=True).click()
                payload = ('Catalog#,Artist,Title,release_id,Date Added,Purchase Month\n'
                           'TEST-001,"Arc, East",Demo Single,98701,2025-03-11,2025-02\n'
                           'TEST-002,Night Arc,Untitled,98702,2025-03-11,')
                page.locator('#collection-file').set_input_files({
                    "name":"demo.csv", "mimeType":"text/csv", "buffer":payload.encode()
                })
                page.get_by_role("button", name="Lokal importieren").click()
                expect(page.get_by_text("Import: 2 neu", exact=False)).to_be_visible()
                expect(page.locator(".shelf-card")).to_have_count(2)
                page.get_by_role("button", name="Plattenkarussell", exact=True).click()
                expect(page.locator("#bin-position")).to_contain_text("1 / 2")
                page.get_by_role("button", name="Nächste Platte").click()
                expect(page.locator("#bin-position")).to_contain_text("2 / 2")
                page.locator("#bin-viewport").press("ArrowLeft")
                expect(page.locator("#bin-position")).to_contain_text("1 / 2")
                expect(page.locator(".bin-sleeve.bin-selected")).to_have_count(1)
                page.get_by_role("button", name="Kaufchronik").click()
                expect(page.get_by_text("Kaufmonat unbekannt")).to_be_visible()
                expect(page.get_by_text("Februar 2025")).to_be_visible()
                page.get_by_role("button", name="Coverregal").click()
                page.locator("#collection-search").fill("single")
                expect(page.locator(".shelf-card")).to_have_count(1)
                page.get_by_role("button", name="Cover für Demo Single verwalten").click()
                expect(page.get_by_role("link", name="Auf Discogs öffnen")).to_have_attribute("href", "https://www.discogs.com/release/98701")
                page.locator("#cover-file").set_input_files({
                    "name":"demo.png", "mimeType":"image/png", "buffer":png()
                })
                page.get_by_role("button", name="Cover speichern").click()
                expect(page.get_by_text("Cover lokal gespeichert.")).to_be_visible()
                thumb = page.locator(".shelf-card .collection-art img")
                expect(thumb).to_be_visible()
                thumb.scroll_into_view_if_needed()
                expect(thumb).to_have_js_property("naturalWidth", 1)
                original_src = thumb.get_attribute("src")
                page.get_by_role("button", name="Cover für Demo Single verwalten").click()
                page.locator("#cover-file").set_input_files({
                    "name":"replacement.png", "mimeType":"image/png", "buffer":png(210, 145, 90)
                })
                page.get_by_role("button", name="Cover speichern").click()
                expect(thumb).not_to_have_attribute("src", original_src)
                expect(thumb).to_have_js_property("naturalWidth", 1)
                page.reload()
                page.get_by_role("button", name="Sammlung", exact=True).click()
                page.locator("#collection-search").fill("single")
                expect(thumb).to_have_count(1)
                page.get_by_role("button", name="Cover für Demo Single verwalten").click()
                page.once("dialog", lambda confirm: confirm.accept())
                page.get_by_role("button", name="Cover entfernen").click()
                expect(thumb).to_have_count(0)
                page.get_by_role("button", name="Kaufchronik").click()
                expect(page.get_by_text("Februar 2025")).to_be_visible()
                page.get_by_role("button", name="Coverregal").click()
                page.get_by_text("Import, Cover und Verwaltung", exact=True).click()
                queried = []

                def mock_cover(route):
                    assert route.request.method == "POST"
                    assert not route.request.post_data
                    path = route.request.url.removeprefix(BASE).removesuffix("/resolve")
                    queried.append(path)
                    if any(f"A{release}/cover" in path for release in (98701, 98703)):
                        request(path, "POST", png(), expected=204)
                        route.fulfill(json={"status":"found"})
                    else:
                        route.fulfill(json={"status":"unmatched"})

                page.route("**/api/collection/*/cover/resolve", mock_cover)
                assert not queried
                page.get_by_role("button", name="Cover automatisch finden").click()
                expect(page.locator("#auto-cover-status")).to_contain_text("2 / 2 geprüft · 1 gefunden")
                expect(thumb).to_have_count(1)
                assert len(queried) == 2

                # Opt-in is explicit and applies on next imports. Existing images are skipped.
                page.get_by_role("checkbox", name="Nach Import automatisch suchen").check()
                page.locator("#collection-file").set_input_files({
                    "name":"demo-new.csv", "mimeType":"text/csv", "buffer":
                        b"Catalog#,Artist,Title,release_id,Date Added,Purchase Month\nTEST-003,Arc,Another demo,98703,,"
                })
                page.get_by_role("button", name="Lokal importieren").click()
                expect(page.locator("#stop-covers")).to_be_hidden()
                expect(page.locator("#collection-message")).to_contain_text("Import: 1 neu")
                page.wait_for_function("() => document.querySelector('#find-covers')?.disabled === false")
                expect(page.locator("#auto-cover-status")).to_contain_text("2 / 2 geprüft · 1 gefunden")
                assert sum("98701" in path for path in queried) == 1
                assert sum("98703" in path for path in queried) == 1
                total_queries = len(queried)
                page.reload()
                page.get_by_role("button", name="Sammlung", exact=True).click()
                page.get_by_text("Import, Cover und Verwaltung", exact=True).click()
                expect(page.get_by_role("checkbox", name="Nach Import automatisch suchen")).to_be_checked()
                assert len(queried) == total_queries, "Reopening alone triggered an external lookup"
                assert page.evaluate("document.documentElement.scrollWidth === document.documentElement.clientWidth")
                page.get_by_role("button", name="Wunschregal", exact=True).click()
                album_token = "00000000-0000-0000-0000-000000000222"
                started = []
                saves = []

                def mock_albums(route):
                    started.append(route.request.post_data_json)
                    route.fulfill(json=[{"token":album_token,"title":"Modal Soul","artist":"Nujabes","year":2005,"preview":True}])

                def mock_record_creation(route):
                    record = route.request.post_data_json
                    saves.append(record.copy())
                    record.pop("albumPick")
                    saved = request("/api/records", "POST", record, expected=201)
                    route.fulfill(status=201, json=saved)

                page.route("**/api/wishlist-albums/search", mock_albums)
                page.route("**/api/wishlist-albums/*/cover", lambda route: route.fulfill(content_type="image/png", body=png()))
                page.route("**/api/records", lambda route: mock_record_creation(route) if route.request.method == "POST" else route.continue_())
                page.get_by_role("button", name="Platte hinzufügen", exact=False).click()
                assert not started
                expect(page.get_by_role("button", name="Fehlende Cover suchen")).to_be_disabled()
                page.get_by_text("Album online suchen", exact=True).click()
                assert not started
                page.get_by_role("searchbox", name="Online-Albumtitel").fill("Modal Soul")
                option = page.get_by_role("button", name="Modal Soul Nujabes", exact=False)
                expect(option).to_be_visible()
                expect(option.locator("img")).to_have_js_property("naturalWidth", 1)
                option.click()
                expect(page.locator('[name="title"]')).to_have_value("Modal Soul")
                expect(page.locator('[name="artist"]')).to_have_value("Nujabes")
                expect(page.locator('[name="budget"]')).to_have_value("")
                page.locator('[name="budget"]').fill("56")
                page.get_by_role("button", name="Speichern").click()
                expect(page.get_by_role("heading", name="Modal Soul")).to_be_visible()
                assert started == [{"title":"Modal Soul"}]
                assert saves[0]["albumPick"] == album_token and saves[0]["budget"] == 5600
                page.get_by_role("button", name="Sammlung", exact=True).click()
                expect(page.get_by_text("Februar 2025")).to_be_visible()
                added = []

                def mock_add_to_collection(route):
                    data = route.request.post_data_json
                    added.append(data.copy())
                    data.pop("albumPick")
                    row = request("/api/collection/manual", "POST", data, expected=201)
                    route.fulfill(status=201, json=row)

                page.route("**/api/collection/manual", mock_add_to_collection)
                page.get_by_role("button", name="Platte hinzufügen", exact=False).click()
                expect(page.get_by_role("heading", name="Zur Sammlung hinzufügen")).to_be_visible()
                expect(page.locator('[name="budget"]')).to_have_count(0)
                page.get_by_text("Album online suchen", exact=True).click()
                page.get_by_role("searchbox", name="Online-Albumtitel").fill("Modal Soul")
                page.get_by_role("button", name="Modal Soul Nujabes", exact=False).click()
                page.locator('[name="purchaseMonth"]').fill("2022-01")
                page.get_by_role("button", name="Speichern").click()
                expect(page.get_by_text("„Modal Soul“ zur Sammlung hinzugefügt.")).to_be_visible()
                expect(page.get_by_text("Jänner 2022")).to_be_visible()
                assert added[0]["albumPick"] == album_token and "budget" not in added[0]
                expect(page.get_by_text("Februar 2025")).to_be_visible()
                page.unroute("**/api/collection/manual")
                page.get_by_role("button", name="Platte hinzufügen", exact=False).click()
                page.locator('[name="title"]').fill("Katalogtest")
                page.locator('[name="artist"]').fill("Fiktiver Artist")
                page.get_by_role("button", name="Speichern").click()
                expect(page.get_by_text("„Katalogtest“ zur Sammlung hinzugefügt.")).to_be_visible()
                page.get_by_role("button", name="Wunschregal", exact=True).click()
                expect(page.locator("#wishlist-view").get_by_text("Katalogtest", exact=True)).to_have_count(0)
                wanted_calls = []
                real_item = next(row for row in request("/api/records") if row["title"] == "Modal Soul")

                def mock_backfill(route):
                    wanted_calls.append(route.request.url)
                    route.fulfill(json={"status":"unmatched"})

                page.route("**/api/records/*/cover/resolve", mock_backfill)
                expect(page.get_by_text("Fiktive Beispielplatten", exact=False)).to_be_visible()
                assert not wanted_calls
                page.get_by_role("button", name="Fehlende Cover suchen").click()
                expect(page.locator("#wishlist-cover-status")).to_contain_text("1 / 1 geprüft")
                expect(page.locator("#wishlist-cover-status")).to_contain_text("1 ohne eindeutiges Cover")
                assert len(wanted_calls) == 1 and real_item["id"] in wanted_calls[0]
                assert not errors, errors
                browser.close()
        finally:
            stop(process)
    print("Crate Index Chromium flow passed (demo, filter, search, price preview, CRUD, reload, cover replacement, automatic-cover opt-in, Modal Soul picker, standalone collection add, wishlist backfill, mobile width).")


if __name__ == "__main__":
    main()
