#!/usr/bin/env bash
set -euo pipefail
# Entry point for Workers Builds configured with the repository root.
exec bash "$(dirname "$0")/../Linienlage/scripts/build-cloudflare-web.sh" "$@"
