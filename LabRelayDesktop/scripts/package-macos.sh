#!/usr/bin/env bash
set -euo pipefail

rid="${1:?expected osx-arm64 or osx-x64}"
out="${2:?expected output directory}"
[[ "$rid" == osx-arm64 || "$rid" == osx-x64 ]]
mkdir -p "$out"
out="$(cd "$out" && pwd)"
here="$(cd "$(dirname "$0")/.." && pwd)"
work="$(mktemp -d)"
mount="$work/mount"
mounted=false
cleanup() {
  if "$mounted"; then hdiutil detach "$mount" -quiet || true; fi
  rm -rf "$work"
}
trap cleanup EXIT
app="$work/staging/LabRelay Desktop.app"
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources" "$mount"
dotnet publish "$here/LabRelayDesktop.csproj" -c Release -r "$rid" --self-contained true -o "$app/Contents/MacOS"
find "$app" -name '*.pdb' -delete
cp "$here/scripts/Info.plist" "$app/Contents/Info.plist"
plutil -lint "$app/Contents/Info.plist"
icons="$work/LabRelay.iconset"
mkdir -p "$icons"
for n in 16 32 128 256 512; do
  sips -z "$n" "$n" "$here/Assets/LabRelay.png" --out "$icons/icon_${n}x${n}.png" >/dev/null
  sips -z "$((n*2))" "$((n*2))" "$here/Assets/LabRelay.png" --out "$icons/icon_${n}x${n}@2x.png" >/dev/null
done
iconutil --convert icns --output "$app/Contents/Resources/LabRelay.icns" "$icons"
codesign --force --deep --sign - "$app"
codesign --verify --deep --strict "$app"
ln -s /Applications "$work/staging/Applications"
case "$rid" in
  osx-arm64) label='AppleSilicon' ;;
  osx-x64) label='Intel' ;;
esac
image="$out/LabRelay-Desktop-macOS-$label.dmg"
hdiutil create -quiet -volname 'LabRelay Desktop' -srcfolder "$work/staging" -format UDZO "$image"
hdiutil attach "$image" -readonly -nobrowse -mountpoint "$mount" -quiet
mounted=true
test -L "$mount/Applications"
codesign --verify --deep --strict "$mount/LabRelay Desktop.app"
"$mount/LabRelay Desktop.app/Contents/MacOS/LabRelayDesktop" --verify "$work/result.txt" || {
  cat "$work/result.txt" || true
  exit 1
}
cat "$work/result.txt"
