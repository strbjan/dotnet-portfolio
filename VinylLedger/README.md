# Crate Index · VinylLedger

A local vinyl wish list and offer comparison tool. Log different shops for a record, compare the **price including shipping**, and check whether it fits your budget. The interface is German; all example records, shops and cover designs are fictional.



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
- Edit or remove wishlist records and offers with the pencil controls. The wishlist never calls a third-party service.

## Under the sleeve

ASP.NET Core Minimal API, C# records, exact integer cents, dependency-free DOM UI, and original SVG cover art. The server validates price ranges, URLs, CSV rows and required fields. The local JSON store serializes writes and replaces the file only after the new data is written. Local storage defaults to `CrateIndex/crate.json` in the user's .NET `LocalApplicationData` directory; back it up separately. This is a one-user, one-server app, not for public deployment. It does not retrieve live prices, apply exchange rates, estimate import fees or execute purchases. Enter only known delivery charges; when comparing offers from overseas, account for any taxes/fees in your budget.

```sh
dotnet build
python3 tests/smoke.py
```

The Python standard-library smoke test launches the compiled app with temporary storage, verifies offer arithmetic, CRUD, local request checks and persistence across restart. The UI can be tested using the above demo flow. To run the optional browser checks, install Playwright separately (`python3 -m pip install playwright`, then `python3 -m playwright install chromium`) and run `python3 tests/browser.py`.

AI-assisted portfolio project. No actual user records, storefront listings, official cover art, or proprietary data are included.

## Keep an existing collection

Open **Sammlung → Import, Cover und Verwaltung** and import a UTF-8 Discogs collection CSV (up to 1 MiB / 10,000 rows). Artist and Title are required; the standard Discogs identifiers and release metadata are read when present. Optional `Purchase Month` values use `YYYY-MM`. Missing months remain unknown: a Discogs **Date Added** is not a purchase date. Browse artwork in **Coverregal**, or switch to **Kaufchronik** for records grouped by known purchase month. A third view, **Plattenkarussell**, shows the same local collection in a round 3D rack with a fixed record-information panel. Swipe or drag horizontally, use its arrow buttons or focus the rack and use Left / Right (Home / End jump to the beginning or end). The rack respects reduced-motion settings. All three views share the same search and cover editor; opening the rack does not fetch cover images from outside the app.

Reimports match a Discogs release ID first, with a deterministic normalized metadata key for rows without IDs. This tracks one row per pressing, not multiple physical copies of an identical release. Blank months on reimport retain a previously known month. Collection data is stored separately in local `collection.json`; clearing the collection leaves the wishlist untouched. Never commit your own exports or collection files. There is no Discogs connection and no network request to an outside service during import.

### Album covers

In **Sammlung**, use **+ Cover** next to a record to attach a local PNG, JPEG or WebP (up to 5 MiB, 6,000px per side and 24 MP). Replacing a cover updates only the cover; reimporting preserves it. If the CSV included a release ID, **Auf Discogs öffnen** opens that exact public release page in a separate tab. Manual uploads never leave the device. Use an image you're entitled to keep locally, and never commit real collection files or covers.

The app stores image bytes under `covers/` in its existing private data directory, not in the application or its public static files. The collection APIs resolve image lookups by release key. Clearing the collection also removes its locally saved covers.

### Find missing covers (optional)

In **Sammlung → Import, Cover und Verwaltung**, click **Cover automatisch finden** to look up all blank cover slots. Nothing is sent on a regular import unless you explicitly check **Nach Import automatisch suchen**. That disabled-by-default preference is saved locally, so it survives reopening the Mac app. Reopening the app alone never starts a search. You can stop a running batch; covers already saved remain. Existing images, including manually added ones, aren't overwritten.

The server sends the album title to Wikidata and compares the reported artist locally. It only requests an image when the public data identifies one unambiguous MusicBrainz album release group, ignoring singles and uncertain results. Cover Art Archive / Internet Archive receive only the public release-group ID or its image path. No CSV, purchase months, Discogs collection IDs, account details, or purchase information are transmitted. The result is a release-group image, not guaranteed to match every individual pressing. No image is shown when metadata is ambiguous, a service is temporarily unavailable, or no cover is provided.

A small set of artist-and-title pairs with historically ambiguous metadata uses verified MusicBrainz album IDs and an alternate release image URL where needed. No cover images are embedded in the repository.

Provider responses are bounded by byte/time limits; redirects are HTTPS and restricted to Cover Art Archive / Internet Archive domains; saved files pass the same raster checks as manual uploads. Batches query one release at a time; recent definitive misses are cached in memory. To run deterministic provider checks without making any public requests:

```sh
dotnet run --project tests/ResolverChecks/VinylLedger.ResolverTests.csproj
```

### Album picker for the wishlist

Choose **Platte hinzufügen → Album online suchen** and type the album title (for example **Modal Soul**). Suggestions appear after a brief pause once you type three characters; Enter or **Alben suchen** searches immediately. Each suggestion includes the verified album and artist, plus a release year and small cover when public metadata is available. Select a result and enter the budget; you can also enter albums manually without accessing any provider.

Only the text typed in the online title field is sent to Wikidata. Cover Art Archive / Internet Archive receive the public release-group ID or its image path. For a known alternate edition, the public release ID may be used. The app does not search merely because the form is opened. Picked covers are stored separately under `wishlist-covers/`; trying the album picker never changes records or covers in **Sammlung**. As elsewhere, archive art is for a release group, not a guarantee of matching the sleeve of a particular pressing.

### Add individual records and fill old wishlist covers

**Sammlung → Platte hinzufügen** works without a CSV. Use the same optional online album picker or enter the title and artist manually. The purchase month is optional and is never inferred from release year or Discogs date added. To distinguish pressings, enter a different catalog number or edition. Matches are rejected rather than overwriting existing collection entries.

In **Wunschregal**, **Fehlende Cover suchen** is an explicit action for existing records with missing artwork. It uses the documented title-only Wikidata / Cover Art Archive flow, with the artist compared locally, and leaves uncertain matches blank. Existing photos and fictional demo sleeves are never replaced. Unlike the separately opt-in collection import setting, the wishlist lookup never starts automatically.

## Optional: private browser service behind Cloudflare Access

The Mac desktop app and normal local mode remain local-only. This optional server
mode binds a fixed IPv4 loopback port and requires a signed Cloudflare Access
application token on every request, including the HTML, covers, and APIs. It does
not open an inbound network port. No actual collection, login token or Cloudflare
credentials belong in Git.

1. In Cloudflare, create a **self-hosted Access application** covering the entire
   hostname, with a policy allowing just your email, and enable the desired login
   method. Copy the application Audience (AUD) and note the Cloudflare One team
   name (without `.cloudflareaccess.com`). Do not share a tunnel token in chat.
2. Start the server with a disposable data folder first. In a terminal here:

   ```sh
   export Vinyl__DataDir="$(mktemp -d)"
   export Vinyl__PrivateAccess__PublicHost="vinyl.example.com"
   export Vinyl__PrivateAccess__Team="<your team name>"
   export Vinyl__PrivateAccess__Audience="<your 64-character app audience>"
   export Vinyl__PrivateAccess__AllowedEmail="<your allowed email>"
   export Vinyl__PrivateAccess__Port="5198"
   dotnet run --no-launch-profile
   ```

3. In the Cloudflare Tunnel, route exactly that hostname to
   `http://127.0.0.1:5198`, preserve/set its HTTP Host Header to the public
   hostname, and turn on **Protect with Access** for the same team/audience.
   Android/iOS browsers must use the public **HTTPS** hostname, not localhost.
   Do not add a generic caching rule for this host. Never expose the local port
   directly or disable the application token check.
4. Before importing a real collection, use a fresh signed-out browser and
   verify that the page, `/api/records` and direct cover URLs all require login.
   Sign in with the allowed email and test adding a disposable record. Only
   after that, stop the test server and point `Vinyl__DataDir` to a backed-up
   data directory. Do not run two app processes against the same directory.

```sh
dotnet run --project tests/PrivateAccessChecks/VinylLedger.PrivateAccessTests.csproj
```

[Cloudflare Access token validation](https://developers.cloudflare.com/cloudflare-one/access-controls/applications/http-apps/authorization-cookie/validating-json/) ·
[Cloudflare Tunnel origin settings](https://developers.cloudflare.com/tunnel/reference/origin-parameters/)
