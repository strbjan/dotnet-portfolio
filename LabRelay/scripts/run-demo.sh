#!/usr/bin/env bash
# Start both loopback services; Ctrl+C shuts down only this script's children.
set -euo pipefail
cd "$(dirname "$0")/.."
dotnet build --nologo
data="${LABRELAY_DATA_DIR:-$PWD/data}"
mkdir -p "$data"
practice_pid=""; lab_pid=""
finish(){
  [ -z "$lab_pid" ] || kill "$lab_pid" 2>/dev/null || true
  [ -z "$practice_pid" ] || kill "$practice_pid" 2>/dev/null || true
}
trap finish EXIT
trap 'exit 130' INT
trap 'exit 143' TERM
LABRELAY_ROLE=practice LABRELAY_DB="$data/practice.db" dotnet bin/Debug/net10.0/LabRelay.dll --urls http://127.0.0.1:5197 &
practice_pid=$!
LABRELAY_ROLE=lab LABRELAY_DB="$data/lab.db" LABRELAY_PRACTICE_URL=http://127.0.0.1:5197/ dotnet bin/Debug/net10.0/LabRelay.dll --urls http://127.0.0.1:5196 &
lab_pid=$!
printf '\nDelivery control: http://127.0.0.1:5196/transport.html\nPress Ctrl+C to stop both local services.\n\n'
while kill -0 "$practice_pid" 2>/dev/null && kill -0 "$lab_pid" 2>/dev/null; do sleep 1; done
printf 'One of the services stopped. See the startup logs above.\n' >&2
exit 1
