#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")"
swift build -c release
bin="$(swift build -c release --show-bin-path)"
app="$PWD/dist/Audio Mixer.app"
mkdir -p "$app/Contents/MacOS"
cp Info.plist "$app/Contents/Info.plist"
cp "$bin/MacAudioMixer" "$app/Contents/MacOS/MacAudioMixer"
codesign --force --sign - "$app"
printf 'Built %s\n' "$app"
