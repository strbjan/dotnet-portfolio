# Crate Index · VinylLedger

A local vinyl wish list and offer comparison tool. Log different shops for a record, compare the **price including shipping**, and check whether it fits your budget. The interface is German; all example records, shops and cover designs are fictional.

![Crate Index vinyl wish list with four fictional records and an offer comparison](docs/screenshot.png)

## Run on a Mac

1. Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) if needed (Arm64 for Apple Silicon; x64 for Intel).
2. Open the `VinylLedger` folder in VS Code. In its terminal, run `dotnet run`. The included VS Code task **Crate Index starten** does the same.
3. Open [http://127.0.0.1:5188](http://127.0.0.1:5188) and click **Beispieldaten laden**.

No Docker, Node.js, database server or API keys. For a test with disposable storage on macOS:

```sh
Vinyl__DataDir="$(mktemp -d)" dotnet run
```

## From crate to checkout

- Add an album, press/format and budget in euros. Each album groups offers for that edition.
- Enter the seller, item price, actual shipping, and vinyl grade; listing links are optional.
- Compare offers sorted by their total. Filter by minimum condition to see the cheapest eligible offer; offers with an unknown grade are excluded when a minimum is set.
- Try **After Hours Transit**: the cheapest example is €50.90 delivered (VG+). Select **NM oder besser** and the lowest qualifying price becomes €60.80.
- Edit or remove records and offers with the pencil controls. Real records are not sent to any service.

## Under the sleeve

ASP.NET Core Minimal API, C# records, exact integer cents, dependency-free DOM UI, and original SVG cover art. The server validates price ranges, URLs, CSV rows and required fields. The local JSON store serializes writes and replaces the file only after the new data is written. Local storage defaults to `CrateIndex/crate.json` in the user's .NET `LocalApplicationData` directory; back it up separately. This is a one-user, one-server app, not for public deployment. It does not retrieve live prices, apply exchange rates, estimate import fees or execute purchases. Enter only known delivery charges; when comparing offers from overseas, account for any taxes/fees in your budget.

```sh
dotnet build
python3 tests/smoke.py
```

The Python standard-library smoke test launches the compiled app with temporary storage, verifies offer arithmetic, CRUD, local request checks and persistence across restart. The UI can be tested using the above demo flow. To run the optional browser checks, install Playwright separately (`python3 -m pip install playwright`, then `python3 -m playwright install chromium`) and run `python3 tests/browser.py`.

AI-assisted portfolio project. No actual user records, storefront listings, official cover art, or proprietary data are included.

## Keep an existing collection

Open **Sammlung** and import a UTF-8 Discogs collection CSV (up to 1 MiB / 10,000 rows). Artist and Title are required; the standard Discogs identifiers and release metadata are read when present. Optional `Purchase Month` values use `YYYY-MM`. Missing months remain unknown: a Discogs **Date Added** is not a purchase date. The app groups by recorded purchase month and displays import counts.

Reimports match a Discogs release ID first, with a deterministic normalized metadata key for rows without IDs. This tracks one row per pressing, not multiple physical copies of an identical release. Blank months on reimport retain a previously known month. Collection data is stored separately in local `collection.json`; clearing the collection leaves the wishlist untouched. Never commit your own exports or collection files. There is no Discogs connection and no network request to an outside service during import.
