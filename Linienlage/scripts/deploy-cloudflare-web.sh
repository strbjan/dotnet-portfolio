#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
# In Workers Builds, run from Linienlage or prefix the command with cd Linienlage.
# Only Cloudflare's trusted production branch may change worker traffic.
[[ "${WORKERS_CI:-}" = 1 && "${WORKERS_CI_BRANCH:-}" = main && "${WORKERS_CI_COMMIT_SHA:-}" =~ ^[0-9a-f]{40}$ ]]
test -s .web-build/wwwroot/index.html
w=./node_modules/.bin/wrangler
config=HostedGateway/wrangler.web.toml
id="$(mktemp)"
trap 'rm -f -- "$id"' EXIT
"$w" versions upload --config "$config" --keep-vars --message "Linienlage ${WORKERS_CI_COMMIT_SHA}" | tee "$id"
version="$(sed -nE 's/^Worker Version ID: ([0-9a-f-]{36})$/\1/p' "$id" | tail -1)"
[[ "$version" =~ ^[0-9a-f]{8}-([0-9a-f]{4}-){3}[0-9a-f]{12}$ ]]
"$w" versions deploy "$version@100%" --config "$config" --yes --message "Linienlage ${WORKERS_CI_COMMIT_SHA}"
