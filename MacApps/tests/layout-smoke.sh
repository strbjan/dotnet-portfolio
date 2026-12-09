#!/usr/bin/env bash
# Exercise builder control flow without requiring real Mac build tooling.
set -euo pipefail
builder="$(cd "$(dirname "$0")/.." && pwd)/build-app.sh"
test_dir="$(mktemp -d)"
trap 'rm -rf -- "$test_dir"' EXIT
mkdir -p "$test_dir/tools" "$test_dir/output with spaces"
cat > "$test_dir/tools/dotnet" <<'MOCK'
#!/usr/bin/env bash
set -euo pipefail
[[ "$1" == publish ]]
project="$(basename "$2" .csproj)"
while [[ $# -gt 1 && "$1" != --output ]]; do shift; done
[[ "$1" == --output ]]
out="$2"
mkdir -p "$out/wwwroot"
touch "$out/wwwroot/index.html" "$out/$project"
chmod +x "$out/$project"
MOCK
cat > "$test_dir/tools/xcrun" <<'MOCK'
#!/usr/bin/env bash
set -euo pipefail
[[ "$1" == swiftc && "$3" == -target ]]
[[ "$4" == x86_64-apple-macosx13.0 ]]
while [[ $# -gt 1 && "$1" != -o ]]; do shift; done
[[ "$1" == -o ]]
touch "$2"
chmod +x "$2"
MOCK
cat > "$test_dir/tools/file" <<'MOCK'
#!/bin/sh
echo 'Mach-O dummy'
MOCK
cat > "$test_dir/tools/plutil" <<'MOCK'
#!/bin/sh
test "$1" = -lint && test -f "$2"
MOCK
cat > "$test_dir/tools/codesign" <<'MOCK'
#!/usr/bin/env bash
last="${!#}"
test -e "$last"
MOCK
chmod +x "$test_dir/tools/"*
run() {
  PATH="$test_dir/tools:$PATH" bash -c 'OSTYPE=darwin-stub; source "$0" "$@"' "$builder" "$@"
}
for key in vinyl incident applydesk; do
  run "$key" x64 "$test_dir/output with spaces"
done
test -x "$test_dir/output with spaces/Crate Index.app/Contents/MacOS/PortfolioLauncher"
test -x "$test_dir/output with spaces/Incident Replay.app/Contents/Resources/backend/IncidentReplay"
test -x "$test_dir/output with spaces/ApplyDesk.app/Contents/Resources/backend/ApplyDesk"
grep -q '<string>local.portfolio.crate-index</string>' "$test_dir/output with spaces/Crate Index.app/Contents/Info.plist"
if run vinyl x64 "$test_dir/output with spaces"; then echo "Would overwrite existing app" >&2; exit 1; fi
if run nonexistent x64 "$test_dir/output with spaces"; then echo "Accepted unknown app" >&2; exit 1; fi
echo "Mac bundle layout smoke passed (mock tools)."
