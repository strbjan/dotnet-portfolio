# .NET Portfolio Demos

Standalone AI-assisted portfolio demos built with C# and .NET. The web apps run locally; each project has a start guide and documented limitations.

| Project | What it does | Platform |
| --- | --- | --- |
| [FreeSize](FileManager/) | Scans a directory and highlights large folders and files to help decide what to clean up. It never deletes or changes files. | Windows, macOS, Linux |
| [Windows Audio Manager](WindowsAudioManager/) | Lists Windows playback devices and exposes volume and mute controls in a desktop app. | Windows |
| [ApplyDesk](ApplyDesk/) | Local job application board with status history, follow-ups and CSV export. | macOS, Windows, Linux |
| [Crate Index](VinylLedger/) | Record wishlist and offer comparison with delivered prices, condition grades, and budgets. | macOS, Windows, Linux |
| [Incident Replay](IncidentReplay/) | Merge application and system logs into a UTC incident timeline with trace and source filters. | macOS, Windows, Linux |

FreeSize and Windows Audio Manager target .NET 8. The other projects target .NET 10.

The repository contains source and synthetic examples only. No employer code, private files, device data, or scan results are included.

## Mac desktop apps

[MacApps](MacApps/) builds Crate Index, Incident Replay, and ApplyDesk as standalone macOS .app bundles. After you build an app on your Mac, it opens in its own window without a browser tab or a separate terminal.
