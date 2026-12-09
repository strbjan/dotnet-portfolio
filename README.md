# .NET Portfolio Demos

Standalone AI-assisted portfolio demos built with C#/.NET and Swift. The web apps run locally; each project has a start guide and documented limitations.

### [⬇ Download FreeSize for macOS](https://github.com/strbjan/dotnet-portfolio/raw/refs/heads/main/FreeSizeMac/downloads/FreeSize-macOS.dmg)

Open the DMG and drag **FreeSize.app** into **Applications**. Universal build for Apple Silicon and Intel, macOS 13+. The downloaded build is ad-hoc signed, not Apple-notarized. [SHA-256](FreeSizeMac/downloads/SHA256SUMS.txt).

| Project | What it does | Platform |
| --- | --- | --- |
| [FreeSize (web demo)](FileManager/) | Scans a directory and highlights large folders and files to help decide what to clean up. It never deletes or changes files. | Windows, macOS, Linux |
| [Windows Audio Manager](WindowsAudioManager/) | Lists Windows playback devices and exposes volume and mute controls in a desktop app. | Windows |
| [ApplyDesk](ApplyDesk/) | Local job application board with status history, follow-ups and CSV export. | macOS, Windows, Linux |
| [Crate Index](VinylLedger/) | Record wishlist and offer comparison with delivered prices, condition grades, and budgets. | macOS, Windows, Linux |
| [Incident Replay](IncidentReplay/) | Merge application and system logs into a UTC incident timeline with trace and source filters. | macOS, Windows, Linux |
| [FreeSize for macOS](FreeSizeMac/) | Native disk-usage analyzer with a size-ranked folder tree and largest files. | macOS |

FreeSize’s web demo and Windows Audio Manager target .NET 8. ApplyDesk, Crate Index and Incident Replay target .NET 10. Native FreeSize uses SwiftUI and AppKit.

The repository contains source and synthetic examples only. No employer code, private files, device data, or scan results are included.

## Mac desktop apps

[MacApps](MacApps/) builds Crate Index, Incident Replay, and ApplyDesk as standalone macOS .app bundles. After you build an app on your Mac, it opens in its own window without a browser tab or a separate terminal.
