# FreeSize for macOS

FreeSize is a native, read-only disk-usage analyzer built with SwiftUI and AppKit. It is an independent, AI-assisted portfolio recreation, not a copy of earlier or third-party code.

- Choose a folder with the macOS picker. Scans run off the UI thread and can be cancelled.
- See total file sizes, drill into a size-ranked folder tree, and reveal large files in Finder.
- The cleanup hint highlights the largest immediate subfolder if it accounts for at least 25% of the current folder's scanned bytes. It never deletes or changes anything.
- Symbolic links are skipped. Unavailable entries and scan limits are shown. Sizes are logical lengths, not disk blocks; compression, sparse files, and hard links can affect the comparison with Finder or available disk space.

### [⬇ Download FreeSize for macOS](https://github.com/strbjan/dotnet-portfolio/releases/download/freesize-v1.0.0/FreeSize-macOS.dmg)

Open the DMG and drag **FreeSize.app** into **Applications**. Universal build for Apple Silicon and Intel, macOS 13+. The downloaded build is ad-hoc signed, not Apple-notarized. [Release SHA-256](https://github.com/strbjan/dotnet-portfolio/releases/download/freesize-v1.0.0/SHA256SUMS.txt). The older [browser demo](../FileManager/) is a separate app.

## Build and run

Requires macOS 13 or later and Xcode or Xcode Command Line Tools.

```sh
bash build.sh
open dist/FreeSize.app
```

The build produces a locally ad-hoc-signed app bundle for the host architecture. To choose another supported architecture and output folder, run `bash build.sh /path/to/output arm64` or `bash build.sh /path/to/output x86_64`. It does not create a Developer ID signature or notarization.

Run the fixture test with `bash test.sh`. It checks exact byte totals, subfolder and file ordering, a symlink loop, and the cleanup hint, using generated files in a temporary directory.
