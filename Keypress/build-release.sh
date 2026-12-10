#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
mkdir -p dist
for rid in "$@"; do
  case "$rid" in osx-arm64|osx-x64|win-x64|win-arm64) ;; *) echo "Unsupported runtime: $rid" >&2; exit 64 ;; esac
  stage="$(mktemp -d)"
  dotnet publish Keypress.csproj -c Release -r "$rid" --self-contained true -o "$stage/publish"
  if [[ "$rid" == osx-* ]]; then
    app="$stage/Keypress.app"
    mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
    mv "$stage/publish/"* "$app/Contents/MacOS/"
    cp Info.plist "$app/Contents/Info.plist"
    if [[ -f Keypress.icns ]]; then cp Keypress.icns "$app/Contents/Resources/"; fi
    codesign --force --deep --sign - "$app"
    codesign --verify --deep --strict "$app"
    ditto -c -k --sequesterRsrc --keepParent "$app" "dist/Keypress-$rid.zip"
  else
    (cd "$stage/publish" && zip -q -r "$OLDPWD/dist/Keypress-$rid.zip" .)
  fi
  rm -r "$stage"
done
