# Portfolio apps for macOS

Build **Crate Index**, **Incident Replay** or **ApplyDesk** as an actual Finder application. Each opens its own AppKit window with an embedded WKWebView. The bundle uses the local browser app’s interface, but runs without a separate browser tab or terminal window. This does not package the hosted editions of ApplyDesk or Vinylify. [FreeSize for macOS](../FreeSizeMac/) and [LabRelay Desktop](../LabRelayDesktop/) have their own build instructions.

## Build on a Mac

You need macOS 13 or later for the launcher, a macOS version supported by the installed .NET SDK, the [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0), and Xcode or its Command Line Tools. If `xcrun --find swiftc` fails, the Apple command to install the Command Line Tools is `xcode-select --install`.

From the repository root in VS Code:

```sh
bash MacApps/build-app.sh vinyl
bash MacApps/build-app.sh incident
# Also supported:
bash MacApps/build-app.sh applydesk
```

Look in `mac-apps/` for the resulting `.app`, then double-click it in Finder. Copy it to Applications if desired. The builder includes the matching .NET runtime, so the resulting bundle does not require the SDK. It signs locally with an ad-hoc signature: not Developer ID signed, not notarized, not a Gatekeeper-ready distribution for other people. Prefer building locally rather than disabling Gatekeeper. The first build may download the official .NET runtime packs.

Optional arguments: `bash MacApps/build-app.sh vinyl arm64 /path/to/output`. Use `arm64` for Apple Silicon and `x64` for Intel; there is no universal binary. The default follows `uname -m`, so explicitly use `arm64` if your terminal runs under Rosetta but you want a native Apple Silicon build. Use a fresh output directory to avoid replacing an existing app bundle.

## What's in the bundle?

- A Swift launcher with the native window and macOS open/save dialogs.
- A self-contained ASP.NET Core backend that starts on a free loopback port. The launcher stops it on a normal close or Quit; Force Quit can leave a local background process behind. The app does not set up a login item or background service.
- Crate Index and ApplyDesk keep the same local data directories as the browser editions. Do not edit the same data by running a terminal edition and its bundled edition at the same time. Incident Replay does not save logs across sessions.
- To keep the window on the local app, external top-level navigation is blocked. Explicitly clicked offer links can open in the default browser. Native open/save dialogs are used for logs and CSV exports where the underlying app supports them.

## Test

`bash MacApps/tests/layout-smoke.sh` exercises the build script's bundle layout and refusal to overwrite using stubbed build tools, including on Linux. It does not replace a real macOS build. On macOS, build and launch the selected apps, import a test file in Incident Replay, and close each app normally. Check that the backend also exits.

The individual projects keep their existing `dotnet run` / browser instructions if you prefer the original workflow.
