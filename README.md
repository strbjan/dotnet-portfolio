# Jan Strubreiter | Software Portfolio

Small, runnable projects in **C# / ASP.NET Core** and **SwiftUI**. The screenshots and examples below use fictional data. No setup is needed to review this page, browse the code, or open a screenshot.

## LabRelay Desktop

**[Download for macOS or Windows](LabRelayDesktop/)** · [Source and architecture](LabRelay/) · [Recorded HTML alternative](https://raw.githubusercontent.com/strbjan/dotnet-portfolio/main/LabRelay/docs/resilience.html)

An Avalonia desktop workbench that starts two real .NET services. Run a lab-report delivery through an outage and a lost acknowledgement, then inspect the receipt, HTTP attempts, and receiver evidence. No separate .NET install.

## Quick review

| Project | What to look for | Review |
| --- | --- | --- |
| **LabRelay** | Two .NET services and two SQLite databases: survive an outage and a lost HTTP ACK without applying a result twice. | [No-install failure replay](https://raw.githubusercontent.com/strbjan/dotnet-portfolio/main/LabRelay/docs/resilience.html) · [Code](LabRelay/) · [Architecture](LabRelay/docs/architecture.md) · [Test runs](https://github.com/strbjan/dotnet-portfolio/actions/workflows/labrelay.yml) |
| **Linienlage Wien** | Blazor transit workbench: official GTFS network, live Wiener Linien feeds via ASP.NET Core, EF Core cache and an interactive incident demo. | [Try online](https://linienlage-wien.aloftlotus16.chatgpt.site) · [Full Mac/Windows app and source](Linienlage/) |
| **Incident Replay** | Trace a fictional checkout failure across four application and system logs on a single UTC timeline. | [Screenshot](IncidentReplay/docs/dashboard.png) · [Parser](IncidentReplay/LogParser.cs) · [Tests](IncidentReplay/tests/) |
| **Crate Index** | Compare landed vinyl prices against a budget. Separate local collection import, exact-cent arithmetic and optional cover lookup. | [Screenshot](VinylLedger/docs/screenshot.png) · [Code](VinylLedger/) · [Tests](VinylLedger/tests/) |
| **ApplyDesk** | Track applications through five states, inspect transitions and export a spreadsheet-safe CSV. | [Screenshot](ApplyDesk/docs/dashboard.png) · [Code](ApplyDesk/) · [Tests](ApplyDesk/tests/) |
| **FreeSize for macOS** | Native, read-only disk scan with cancellable background work, folder sizes and a largest-files view. | [Code](FreeSizeMac/) · [Scan fixtures](FreeSizeMac/tests/) · [Download for macOS](https://github.com/strbjan/dotnet-portfolio/raw/refs/heads/main/FreeSizeMac/downloads/FreeSize-macOS.dmg) |
| **Windows Audio Manager** | WinForms playback-device listing and endpoint volume and mute through NAudio. | [Code and Windows test instructions](WindowsAudioManager/) |
| **Mac Audio Mixer (preview)** | Native macOS menu-bar mixer with device controls and an opt-in experimental route for one audio app. | [Source, test procedure and limitations](MacAudioMixer/) |

## What a 60-second walkthrough looks like

**LabRelay:** Put the practice offline, let the durable outbox recover, then watch a correction commit while its acknowledgement is lost. Retry the same message and verify one receiver-side application. The trace and synthetic database state show what actually happened.

**Incident Replay:** Load the fictional demo and select the highlighted trace. Compare the database connection wait with the gateway error. The raw inspector shows timestamps, sources and the common trace ID, while the UI distinguishes correlation from a proven cause.

**Crate Index:** Load sample data. Compare the €50.90 delivered price with the €68 budget. Set the minimum condition to **NM** and see the next eligible offer. The public demo data has no real collection, sellers, prices or artwork.

**ApplyDesk:** Load examples, move one application from **Beworben** to **Gespräch**, then reopen it to see the timestamped status history. Filter for due follow-ups or download the CSV.

## Run or download (optional)

- **Web apps:** Install the .NET 10 SDK, open the individual project folder in VS Code, and follow its README. Each includes a local sample workflow.
- **Native FreeSize:** [Download the verified DMG](https://github.com/strbjan/dotnet-portfolio/raw/refs/heads/main/FreeSizeMac/downloads/FreeSize-macOS.dmg), open it, and drag **FreeSize.app** into **Applications**. Supports macOS 13+; the universal build is ad-hoc signed, not Apple-notarized. [SHA-256](FreeSizeMac/downloads/SHA256SUMS.txt) · [Build from source](FreeSizeMac/).
- **Mac app bundles for the web tools:** [MacApps](MacApps/) builds Crate Index, Incident Replay and ApplyDesk in their own macOS windows. A [previous browser-based FreeSize demo](FileManager/) is retained separately.
- **Windows Audio Manager** and the earlier FreeSize web demo target .NET 8. The Windows Audio Manager targets Windows only.

These are AI-assisted personal portfolio demos. They do not include BRZ or other employer code, private collection data, application documents, or production logs.
