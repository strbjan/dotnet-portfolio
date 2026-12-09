"""Optional Chromium end-to-end check; requires pip install playwright."""
import os
import tempfile
from pathlib import Path
from playwright.sync_api import expect, sync_playwright
from smoke import BASE, start, stop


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
                expect(page.get_by_role("heading", name="Deine Sammlung.")).to_be_visible()
                payload = ('Catalog#,Artist,Title,release_id,Date Added,Purchase Month\n'
                           'TEST-001,"Arc, East",Demo Single,98701,2025-03-11,2025-02\n'
                           'TEST-002,Night Arc,Untitled,98702,2025-03-11,')
                page.locator('#collection-file').set_input_files({
                    "name":"demo.csv", "mimeType":"text/csv", "buffer":payload.encode()
                })
                page.get_by_role("button", name="Lokal importieren").click()
                expect(page.get_by_text("Import: 2 neu", exact=False)).to_be_visible()
                expect(page.get_by_text("Kaufmonat unbekannt")).to_be_visible()
                expect(page.get_by_text("Februar 2025")).to_be_visible()
                page.locator("#collection-search").fill("single")
                expect(page.locator(".library-record")).to_have_count(1)
                assert page.evaluate("document.documentElement.scrollWidth === document.documentElement.clientWidth")
                assert not errors, errors
                browser.close()
        finally:
            stop(process)
    print("Crate Index Chromium flow passed (demo, filter, search, price preview, CRUD, reload, mobile width).")


if __name__ == "__main__":
    main()
