#!/usr/bin/env bash
# Build on macOS, where the system AppKit/WebKit SDK is available.
set -euo pipefail

usage() {
  printf 'Usage: %s <vinyl|incident|applydesk> [arm64|x64] [output-directory]\n' "${0##*/}" >&2
  exit 2
}

[[ $# -ge 1 && $# -le 3 ]] || usage
case "$1" in
  vinyl) name="Crate Index"; project=VinylLedger; id=crate-index ;;
  incident) name="Incident Replay"; project=IncidentReplay; id=incident-replay ;;
  applydesk) name=ApplyDesk; project=ApplyDesk; id=apply-desk ;;
  *) usage ;;
esac
[[ ${OSTYPE:-} == darwin* ]] || { echo "Run the native builder on macOS." >&2; exit 1; }
architecture="${2:-$(uname -m)}"
case "$architecture" in
  arm64) swift_arch=arm64 ;;
  x86_64|x64) architecture=x64; swift_arch=x86_64 ;;
  *) usage ;;
esac

for cmd in dotnet xcrun codesign plutil file; do
  command -v "$cmd" >/dev/null || { printf 'Missing required command: %s\n' "$cmd" >&2; exit 1; }
done
script_dir="$(cd "$(dirname "$0")" && pwd)"
repo="$(cd "$script_dir/.." && pwd)"
output="${3:-$PWD/mac-apps}"
mkdir -p "$output"
output="$(cd "$output" && pwd)"
destination="$output/$name.app"
if [[ -e "$destination" || -L "$destination" ]]; then
  printf 'Already exists: %s\nChoose a fresh output directory to avoid overwriting it.\n' "$destination" >&2
  exit 1
fi

scratch="$(mktemp -d "$output/.portfolio-app.XXXXXXXX")"
trap 'rm -rf -- "$scratch"' EXIT
build="$scratch/$name.app"
mkdir -p "$build/Contents/MacOS" "$build/Contents/Resources/backend"

case "$project" in
  ApplyDesk) framework=net10.0 ;;
  VinylLedger|IncidentReplay) framework=net10.0 ;;
esac
dotnet publish "$repo/$project/$project.csproj" --configuration Release --framework "$framework" \
  --runtime "osx-$architecture" --self-contained true \
  -p:PublishSingleFile=false -p:UseAppHost=true -p:DebugType=none \
  --output "$build/Contents/Resources/backend"
test -x "$build/Contents/Resources/backend/$project"
test -f "$build/Contents/Resources/backend/wwwroot/index.html"

cat > "$build/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
  <key>CFBundleName</key><string>$name</string>
  <key>CFBundleDisplayName</key><string>$name</string>
  <key>CFBundleExecutable</key><string>PortfolioLauncher</string>
  <key>CFBundleIdentifier</key><string>local.portfolio.$id</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>1.0</string>
  <key>CFBundleVersion</key><string>1</string>
  <key>LSMinimumSystemVersion</key><string>13.0</string>
  <key>NSHighResolutionCapable</key><true/>
  <key>NSAppTransportSecurity</key><dict>
    <key>NSAllowsLocalNetworking</key><true/>
    <key>NSExceptionDomains</key><dict>
      <key>127.0.0.1</key><dict><key>NSExceptionAllowsInsecureHTTPLoads</key><true/></dict>
    </dict>
  </dict>
  <key>PortfolioBackendExecutable</key><string>$project</string>
</dict></plist>
PLIST
plutil -lint "$build/Contents/Info.plist"
xcrun swiftc -O -target "$swift_arch-apple-macosx13.0" -framework AppKit -framework WebKit \
  "$script_dir/Launcher.swift" -o "$build/Contents/MacOS/PortfolioLauncher"
if [[ "$project" == ApplyDesk ]]; then
  iconset="$scratch/ApplyDesk.iconset"
  mkdir "$iconset"
  xcrun swift "$script_dir/ApplyDeskIcon.swift" "$scratch/icon.png"
  for size in 16 32 128 256 512; do
    sips -z "$size" "$size" "$scratch/icon.png" --out "$iconset/icon_${size}x${size}.png" >/dev/null
    double=$((size*2))
    sips -z "$double" "$double" "$scratch/icon.png" --out "$iconset/icon_${size}x${size}@2x.png" >/dev/null
  done
  iconutil -c icns "$iconset" -o "$build/Contents/Resources/ApplyDesk.icns"
  /usr/libexec/PlistBuddy -c 'Add :CFBundleIconFile string ApplyDesk.icns' "$build/Contents/Info.plist"
  /usr/libexec/PlistBuddy -c 'Set :CFBundleShortVersionString 1.1' "$build/Contents/Info.plist"
fi
# Runtime native libraries and the backend host must themselves be executable on
# Apple Silicon, even though the app bundle stores them inside Resources.
while IFS= read -r -d '' candidate; do
  if [[ "$(file -b "$candidate")" == *Mach-O* ]]; then
    codesign --force --sign - "$candidate"
  fi
done < <(find "$build/Contents/Resources/backend" -type f -print0)
codesign --force --sign - "$build"
codesign --verify --deep --strict "$build"
# The destination was checked above; do not merge into an existing bundle.
[[ ! -e "$destination" && ! -L "$destination" ]]
mv "$build" "$destination"
printf '\nApp erstellt: %s\n' "$destination"
