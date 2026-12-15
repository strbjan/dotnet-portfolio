# FreeSize · local browser demo

For the current native macOS app and download, see [FreeSize for macOS](../FreeSizeMac/). This is the earlier, separate browser-based demo.

A read-only disk-usage analyzer demo using C#, .NET 8 and ASP.NET Core Razor Pages. Paste a local directory path and see the total size, file count, largest immediate subfolders and largest individual files. It is an independent portfolio recreation, not a copy of any earlier or third-party code.

## Quick start

From this directory, with the .NET 8 SDK installed:

```sh
dotnet run
```

Open <http://localhost:5081>. Paste the absolute path of a folder on the computer running the app and click **Scan folder**. No folders are scanned until you request a scan. The server is loopback-only; do not expose this personal tool through a proxy. Optionally set `FreeSize__Port` to change the port.

## What the numbers mean

- The scan sums logical file lengths, not disk blocks. Sparse files and compression can differ substantially from allocated space; hard-linked entries may be counted more than once.
- Folder totals roll up scanned descendants. Links and junctions are skipped to avoid following them into unrelated directories or loops. Inaccessible or disappearing descendants are counted as skipped. The app does not open file contents or write to the scanned tree.
- The demo limits a scan to 250,000 entries and 64 levels. When either limit is reached, displayed totals are partial. Size ordering uses byte counts; the largest-file list keeps only 15 entries while scanning.

Run the end-to-end fixture with `bash scripts/smoke.sh`. It checks actual HTTP use with generated files, size aggregation, link skipping, and rejected invalid requests.

The cleanup hint flags the largest immediate subfolder when it accounts for at least a quarter of scanned bytes. Ranking at a single level avoids showing both a folder and its descendants as separate cleanup candidates; scan a more specific folder to drill down. The hint is about size only, not whether anything is safe to remove.
