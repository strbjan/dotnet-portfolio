#!/usr/bin/env bash
set -euo pipefail

src="$(cd "$(dirname "$0")" && pwd)"
output="${1:-$src/dist}"
arch="${2:-$(uname -m)}"
if [[ "$(uname -s)" != Darwin ]]; then
    echo "FreeSize uses native macOS frameworks. Build it on a Mac with Xcode Command Line Tools." >&2
    exit 1
fi
if [[ "$arch" != arm64 && "$arch" != x86_64 ]]; then
    echo "Usage: $0 [output-directory] [arm64 | x86_64]" >&2
    exit 2
fi

app="$output/FreeSize.app"
mkdir -p "$app/Contents/MacOS"
cp "$src/Info.plist" "$app/Contents/Info.plist"
plutil -lint "$app/Contents/Info.plist" > /dev/null
xcrun swiftc -swift-version 5 -parse-as-library -O -module-name FreeSize \
    -sdk "$(xcrun --show-sdk-path --sdk macosx)" -target "$arch-apple-macosx13.0" \
    -framework SwiftUI -framework AppKit "$src/Sources/DiskScanner.swift" "$src/Sources/FreeSizeApp.swift" \
    -o "$app/Contents/MacOS/FreeSize"
codesign --force --sign - "$app"
codesign --verify --strict "$app"
echo "$app"
