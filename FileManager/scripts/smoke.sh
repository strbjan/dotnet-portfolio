#!/usr/bin/env bash
set -euo pipefail

cd "$(dirname "$0")/.."
temp="$(mktemp -d)"
port="${SMOKE_PORT:-5089}"
cleanup() {
  if [[ -n "${pid:-}" ]]; then kill "$pid" 2>/dev/null || true; wait "$pid" 2>/dev/null || true; fi
  rm -rf "$temp"
}
trap cleanup EXIT
mkdir -p "$temp/fixtures/archive/deep" "$temp/fixtures/docs"
printf 'small' > "$temp/fixtures/root.txt"
printf '1234567890' > "$temp/fixtures/docs/notes.txt"
dd if=/dev/zero of="$temp/fixtures/archive/deep/big.bin" bs=1024 count=2 2>/dev/null
ln -s "$temp/fixtures" "$temp/fixtures/archive/cycle"

dotnet build --nologo
FreeSize__Port="$port" dotnet bin/Debug/net8.0/FileManager.dll > "$temp/server.log" 2>&1 &
pid=$!
url="http://localhost:$port"
for i in {1..100}; do
  if curl -fsS -c "$temp/cookies" "$url/" > "$temp/index" 2>/dev/null; then break; fi
  sleep 0.1
done
if [[ ! -s "$temp/index" ]]; then cat "$temp/server.log"; exit 1; fi
token="$(python3 - "$temp/index" <<'PY'
import re, pathlib, sys
html = pathlib.Path(sys.argv[1]).read_text()
print(re.search(r'name="__RequestVerificationToken"[^>]+value="([^"]+)"', html).group(1))
PY
)"
curl -fsS -b "$temp/cookies" --data-urlencode "Folder=$temp/fixtures" \
  --data-urlencode "__RequestVerificationToken=$token" "$url/" > "$temp/report"
grep -q 'data-total-bytes="2063"' "$temp/report"
grep -q 'data-file-count="3"' "$temp/report"
grep -q 'data-folder-count="3"' "$temp/report"
grep -q 'data-links-skipped="1"' "$temp/report"
grep -q 'Start reviewing here: archive' "$temp/report"
grep -q 'big.bin' "$temp/report"
[[ "$(curl -s -o /dev/null -w '%{http_code}' -d "Folder=$temp/fixtures" "$url/")" == 400 ]]
[[ "$(curl -s -o /dev/null -w '%{http_code}' -H 'Host: external.example' "$url/")" == 400 ]]
curl -fsS -b "$temp/cookies" --data-urlencode "Folder=relative/path" \
  --data-urlencode "__RequestVerificationToken=$token" "$url/" | grep -q 'Enter an absolute path'
echo "FreeSize HTTP smoke test passed."
