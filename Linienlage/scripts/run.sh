#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
bash scripts/build.sh
cd Server
exec dotnet run --no-build -c Release --no-launch-profile --urls http://127.0.0.1:5201
